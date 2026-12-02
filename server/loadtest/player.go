package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"math"
	"math/rand/v2"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/balance"
)

// Game porte les réglages de balance/ dont dépend un joueur simulé : aucune valeur
// d'équilibrage n'est écrite ici.
type Game struct {
	health     map[string]int   // vie de chaque type de robot
	bullet     int              // dégâts d'une balle de pistolet au point faible
	intervalMs float64          // millisecondes entre deux tirs de pistolet
	maxHealth  int              // vie du joueur
	groupDelay [2]time.Duration // pause entre deux groupes (spawn.json, next_group_delay_s)
	perHour    int              // demandes de rencontre admises par heure
}

// pistol est l'arme de départ, débloquée pour tout joueur.
const pistol = "PISTOL"

// NewGame lit les réglages de cfg.
func NewGame(cfg *balance.Config) (*Game, error) {
	gun, ok := cfg.Weapons.Weapons[pistol]
	if !ok || gun.Damage <= 0 {
		return nil, fmt.Errorf("weapons.json : pas de %s utilisable", pistol)
	}
	rate, _ := gun.FireRatePerS.MustRat().Float64()
	weak, _ := cfg.Weapons.WeakPointMultiplier.MustRat().Float64()
	var raw struct {
		Delay struct{ Min, Max float64 } `json:"next_group_delay_s"`
	}
	var player struct {
		MaxHealth int `json:"max_health"`
	}
	if err := errors.Join(json.Unmarshal(cfg.Raw["spawn.json"], &raw), json.Unmarshal(cfg.Raw["player.json"], &player)); err != nil {
		return nil, fmt.Errorf("réglages illisibles : %w", err)
	}
	if raw.Delay.Max < raw.Delay.Min || raw.Delay.Min <= 0 || player.MaxHealth <= 0 {
		return nil, errors.New("spawn.json next_group_delay_s ou player.json max_health absent ou incohérent")
	}
	g := &Game{
		health: map[string]int{},
		// Arrondi vers le bas : le joueur tire au moins autant de balles que le serveur
		// en exige.
		bullet:     max(1, int(math.Floor(float64(gun.Damage)*weak))),
		intervalMs: 1000 / rate,
		maxHealth:  player.MaxHealth,
		groupDelay: [2]time.Duration{seconds(raw.Delay.Min), seconds(raw.Delay.Max)},
		perHour:    cfg.Progression.Plausibility.MaxRequestsPerHour,
	}
	for name, robot := range cfg.Robots.Robots {
		g.health[name] = robot.Health
	}
	return g, nil
}

func seconds(s float64) time.Duration { return time.Duration(s * float64(time.Second)) }

// Robot est un robot délivré par rpc_request_encounter.
type Robot struct {
	RobotID int    `json:"robot_id"`
	Type    string `json:"type"`
}

// Kill et Summary suivent l'entrée de rpc_complete_encounter (docs/rpc.md).
type Kill struct {
	RobotID   int    `json:"robot_id"`
	Weapon    string `json:"weapon"`
	WeakPoint bool   `json:"weak_point"`
	AtMs      int64  `json:"at_ms"`
}

// Summary est le résumé de combat envoyé au serveur.
type Summary struct {
	EncounterID string `json:"encounter_id"`
	DurationMs  int64  `json:"duration_ms"`
	ShotsFired  int64  `json:"shots_fired"`
	Kills       []Kill `json:"kills"`
	DamageTaken int    `json:"damage_taken"`
	Died        bool   `json:"died"`
}

// Combat invente un combat plausible contre robots, au pistolet (seule arme débloquée à
// coup sûr) : de 8 à 15 s par robot, au moins 30 s, une précision de 33 à 66 %, et une
// mort avec la probabilité deathRate, avant d'avoir détruit tout le groupe. La durée
// rendue est celle du combat : le joueur l'attend avant d'envoyer son résumé.
func (g *Game) Combat(rng *rand.Rand, id string, robots []Robot, deathRate float64) Summary {
	s := Summary{EncounterID: id, DamageTaken: rng.IntN(g.maxHealth), Kills: []Kill{}}
	killed := len(robots)
	if rng.Float64() < deathRate {
		s.Died, s.DamageTaken, killed = true, g.maxHealth, rng.IntN(len(robots))
	}
	// Le moins de balles possible, chaque balle au point faible : la borne du serveur.
	minShots := 0
	for _, robot := range robots[:killed] {
		minShots += (g.health[robot.Type] + g.bullet - 1) / g.bullet
	}
	shots := int(math.Ceil(float64(minShots) * (1.5 + 1.5*rng.Float64())))
	perRobot := 8000 + rng.IntN(7001)
	duration := max(int64(30000), int64(perRobot*len(robots)))
	// Assez de temps pour tirer ces balles à la cadence du pistolet, avec une marge.
	duration = max(duration, int64(math.Ceil(float64(shots)*g.intervalMs*1.2)))
	s.DurationMs, s.ShotsFired = duration, int64(shots)
	for i, robot := range robots[:killed] {
		s.Kills = append(s.Kills, Kill{
			RobotID: robot.RobotID, Weapon: pistol, WeakPoint: rng.IntN(3) == 0,
			AtMs: duration * int64(i+1) / int64(len(robots)),
		})
	}
	return s
}

// GroupDelay tire la pause entre deux groupes.
func (g *Game) GroupDelay(rng *rand.Rand) time.Duration {
	return g.groupDelay[0] + time.Duration(rng.Int64N(int64(g.groupDelay[1]-g.groupDelay[0])+1))
}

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
