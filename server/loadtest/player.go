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
// l'appareil, profil, entrée dans une cellule, puis des groupes enchaînés au rythme du
// jeu, avec un passage aux classements et au profil entre deux groupes. Seuls les
// appels réseau sont réels ; le combat est une attente de sa durée.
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
	for group := 0; ctx.Err() == nil; group++ {
		// Un joueur change parfois de cellule en marchant.
		if p.RNG.IntN(10) == 0 {
			cell = b.Cells[p.RNG.IntN(len(b.Cells))]
			_, _ = c.RPC(ctx, session, "rpc_enter_cell", map[string]string{"cell": cell}, nil)
		}
		var e issued
		input := map[string]any{"cell": cell, "playable_area_m2": 8 + p.RNG.Float64()*140, "device_tier": tiers[p.RNG.IntN(3)]}
		code, err := c.RPC(ctx, session, "rpc_request_encounter", input, &e)
		if err != nil || code != "" || len(e.Robots) == 0 {
			// Limite horaire atteinte ou panne : le joueur attend avant de réessayer.
			if !b.Sleep(ctx, time.Hour/time.Duration(max(p.Game.perHour, 1))) {
				return
			}
			continue
		}
		c.Recorder.Encounter("issued")
		summary := p.Game.Combat(p.RNG, e.EncounterID, e.Robots, b.DeathRate)
		if !b.Sleep(ctx, time.Duration(summary.DurationMs)*time.Millisecond) {
			return
		}
		code, err = c.RPC(ctx, session, "rpc_complete_encounter", summary, nil)
		switch {
		case err != nil:
		case code == "IMPLAUSIBLE":
			c.Recorder.Encounter("implausible")
		case code == "":
			c.Recorder.Encounter("completed")
			if summary.Died {
				c.Recorder.Encounter("died")
			}
		}
		// Entre deux groupes : le profil après chaque groupe (écran de fin), les
		// classements un groupe sur trois.
		_, _ = c.RPC(ctx, session, "rpc_get_profile", nil, nil)
		if group%3 == 2 {
			kind := []string{"WEEKLY", "BEST_STREAK"}[p.RNG.IntN(2)]
			_, _ = c.RPC(ctx, session, "rpc_get_leaderboard", map[string]string{"kind": kind, "cursor": ""}, nil)
		}
		if !b.Sleep(ctx, p.Game.GroupDelay(p.RNG)) {
			return
		}
	}
}
