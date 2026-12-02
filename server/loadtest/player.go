package loadtest

import (
	"context"
	"math/rand/v2"
	"time"
)

// Behavior règle le comportement d'un joueur simulé.
type Behavior struct {
	Cells     []string // cellules H3 où les joueurs se répartissent
	DeathRate float64  // probabilité de mourir pendant un groupe
	// Sleep attend d pour un joueur ; rend faux si le test s'arrête pendant l'attente.
	Sleep func(ctx context.Context, d time.Duration) bool
}

// Player est un joueur simulé.
type Player struct {
	Client   *Client
	Game     *Game
	Behavior Behavior
	DeviceID string
	RNG      *rand.Rand
}

type issued struct {
	EncounterID string  `json:"encounter_id"`
	Robots      []Robot `json:"robots"`
}

// Run joue jusqu'à l'arrêt de ctx, comme un vrai joueur en solo : connexion par
// l'appareil, profil (une fois, au démarrage de l'appli : AppBootstrap), entrée dans une
// cellule, puis des groupes enchaînés au rythme du jeu, avec un passage aux classements
// de temps en temps. Seuls les appels réseau sont réels ; le combat est une attente de sa
// durée.
//
// Sans rencontre du serveur, le vrai client joue un groupe généré localement, sans
// crédit, puis redemande (GameSimulation.StartLocalEncounter) : le joueur attend donc un
// combat et la pause entre deux groupes. Seul RATE_LIMITED, limite horaire du contrat,
// le fait attendre la part d'une heure d'une demande.
func (p *Player) Run(ctx context.Context) {
	b, c := p.Behavior, p.Client
	session, err := c.Authenticate(ctx, p.DeviceID)
	if err != nil {
		return
	}
	c.Recorder.PlayerOnline()
	cell := b.Cells[p.RNG.IntN(len(b.Cells))]
	_, _ = c.RPC(ctx, session, "rpc_get_profile", nil, nil)
	_, _ = c.RPC(ctx, session, "rpc_enter_cell", map[string]string{"cell": cell}, nil)
	tiers := []string{"A", "B", "C"}
	var last Summary   // dernier résumé construit
	unsettled := false // son envoi n'a reçu aucune réponse du contrat
	robots := 1        // taille du dernier groupe délivré, pour un groupe local
	for group := 0; ctx.Err() == nil; group++ {
		// Un joueur change parfois de cellule en marchant.
		if p.RNG.IntN(10) == 0 {
			cell = b.Cells[p.RNG.IntN(len(b.Cells))]
			_, _ = c.RPC(ctx, session, "rpc_enter_cell", map[string]string{"cell": cell}, nil)
		}
		var e issued
		input := map[string]any{"cell": cell, "playable_area_m2": 8 + p.RNG.Float64()*140, "device_tier": tiers[p.RNG.IntN(3)]}
		code, err := c.RPC(ctx, session, "rpc_request_encounter", input, &e)
		var wait time.Duration
		switch {
		case err == nil && code == "" && len(e.Robots) > 0 && e.EncounterID == last.EncounterID && unsettled:
			// Redélivrée : le résumé n'était pas arrivé. Comme RpcBackend (ADR 0005), il
			// est renvoyé, puis la demande refaite.
			c.Recorder.Encounter("redelivered")
			if unsettled = p.complete(ctx, session, last); !unsettled {
				continue
			}
			// Toujours sans réponse : RpcBackend rend l'erreur, le groupe est local.
			c.Recorder.Encounter("local")
			wait = p.Game.LocalGroup(p.RNG, robots)
		case err == nil && code == "" && len(e.Robots) > 0 && e.EncounterID != last.EncounterID:
			c.Recorder.Encounter("issued")
			robots = len(e.Robots)
			last = p.Game.Combat(p.RNG, e.EncounterID, e.Robots, b.DeathRate)
			if !b.Sleep(ctx, time.Duration(last.DurationMs)*time.Millisecond) {
				return
			}
			unsettled = p.complete(ctx, session, last)
			wait = p.Game.GroupDelay(p.RNG)
		case err == nil && code == "RATE_LIMITED":
			wait = time.Hour / time.Duration(max(p.Game.perHour, 1))
		default:
			// Panne, autre erreur, rencontre vide ou déjà terminée : groupe local.
			c.Recorder.Encounter("local")
			wait = p.Game.LocalGroup(p.RNG, robots)
		}
		if group%3 == 2 {
			kind := []string{"WEEKLY", "BEST_STREAK"}[p.RNG.IntN(2)]
			_, _ = c.RPC(ctx, session, "rpc_get_leaderboard", map[string]string{"kind": kind, "cursor": ""}, nil)
		}
		if !b.Sleep(ctx, wait) {
			return
		}
	}
}

// complete envoie le résumé s ; rend vrai s'il reste à renvoyer, faute de réponse du
// contrat (panne malgré les nouvelles tentatives).
func (p *Player) complete(ctx context.Context, session *Session, s Summary) bool {
	code, err := p.Client.RPC(ctx, session, "rpc_complete_encounter", s, nil)
	switch {
	case err != nil:
		return true
	case code == "IMPLAUSIBLE":
		p.Client.Recorder.Encounter("implausible")
	case code == "":
		p.Client.Recorder.Encounter("completed")
		if s.Died {
			p.Client.Recorder.Encounter("died")
		}
	}
	return false
}
