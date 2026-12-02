package loadtest

import (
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
	duration := combatMs(rng, len(robots))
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

// combatMs tire la durée d'un combat contre n robots : de 8 à 15 s par robot, 30 s au moins.
func combatMs(rng *rand.Rand, n int) int64 {
	return max(int64(30000), int64((8000+rng.IntN(7001))*n))
}

// LocalGroup tire le temps qu'un joueur passe sur un groupe généré localement, quand le
// serveur ne lui en a pas délivré (GameSimulation.StartLocalEncounter) : un combat contre
// n robots, puis la pause avant de redemander une rencontre.
func (g *Game) LocalGroup(rng *rand.Rand, n int) time.Duration {
	return time.Duration(combatMs(rng, max(n, 1)))*time.Millisecond + g.GroupDelay(rng)
}

// GroupDelay tire la pause entre deux groupes.
func (g *Game) GroupDelay(rng *rand.Rand) time.Duration {
	return g.groupDelay[0] + time.Duration(rng.Int64N(int64(g.groupDelay[1]-g.groupDelay[0])+1))
}
