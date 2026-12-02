package loadtest

import (
	"encoding/json"
	"math/rand/v2"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

const balanceDir = "../../balance"

func loadGame(t *testing.T) (*balance.Config, *Game) {
	t.Helper()
	cfg, err := balance.Load(balanceDir)
	if err != nil {
		t.Fatal(err)
	}
	game, err := NewGame(cfg)
	if err != nil {
		t.Fatal(err)
	}
	return cfg, game
}

// Chaque résumé inventé passe les contrôles de vraisemblance du serveur, ceux-là mêmes
// qu'appelle rpc_complete_encounter : avec le pistolet seul (joueur de niveau 1) comme
// avec le pistolet et le fusil d'assaut, et un temps écoulé égal à la durée du combat
// (le joueur attend cette durée avant d'envoyer).
func TestCombatSummariesPassServerPlausibility(t *testing.T) {
	cfg, game := loadGame(t)
	types := []string{"SCOUT", "SOLDIER", "BRUTE", "MARKSMAN"}
	rng := rand.New(rand.NewPCG(7, 7))
	deaths, partial := 0, 0
	for round := range 3000 {
		robots := make([]Robot, 1+rng.IntN(12))
		composition := encounter.Composition{}
		for i := range robots {
			robots[i] = Robot{RobotID: i + 1, Type: types[rng.IntN(len(types))]}
			composition.Robots = append(composition.Robots, spawn.Robot{RobotID: i + 1, Type: robots[i].Type})
		}
		s := game.Combat(rng, "id", robots, 0.3)
		if s.Died {
			deaths++
			if len(s.Kills) < len(robots) {
				partial++
			}
			if s.DamageTaken != game.maxHealth {
				t.Fatalf("mort avec %d dégâts subis", s.DamageTaken)
			}
		} else if len(s.Kills) != len(robots) {
			t.Fatalf("groupe vivant sans tous ses kills : %+v", s)
		}
		if s.DurationMs < 30000 || s.Kills == nil {
			t.Fatalf("combat de %d ms, kills %v", s.DurationMs, s.Kills)
		}
		kills := make([]encounter.Kill, len(s.Kills))
		for i, k := range s.Kills {
			kills[i] = encounter.Kill{RobotID: int64(k.RobotID), Weapon: k.Weapon, WeakPoint: k.WeakPoint, AtMs: k.AtMs}
		}
		summary := encounter.Summary{DurationMs: s.DurationMs, ShotsFired: s.ShotsFired, Kills: kills, DamageTaken: int64(s.DamageTaken), Died: s.Died}
		for _, arsenal := range [][]string{{"PISTOL"}, {"PISTOL", "ASSAULT_RIFLE"}} {
			arsenals := make([][]string, len(kills)+1)
			for i := range arsenals {
				arsenals[i] = arsenal
			}
			if v := encounter.CheckPlausibility(cfg, composition, summary, arsenals, s.DurationMs); v != nil {
				t.Fatalf("tour %d, arsenal %v : %s %v pour %+v", round, arsenal, v.Rule, v.Detail, s)
			}
		}
	}
	if deaths < 700 || deaths > 1100 || partial != deaths {
		t.Errorf("%d morts sur 3000 pour une probabilité de 0,3, %d avec un groupe incomplet", deaths, partial)
	}
}

// Les rythmes viennent de balance/ : pause entre deux groupes et limite horaire.
func TestGameReadsBalance(t *testing.T) {
	cfg, game := loadGame(t)
	var spawnFile struct {
		Delay struct{ Min, Max float64 } `json:"next_group_delay_s"`
	}
	if err := json.Unmarshal(cfg.Raw["spawn.json"], &spawnFile); err != nil {
		t.Fatal(err)
	}
	low, high := seconds(spawnFile.Delay.Min), seconds(spawnFile.Delay.Max)
	rng := rand.New(rand.NewPCG(1, 2))
	for range 1000 {
		if d := game.GroupDelay(rng); d < low || d > high {
			t.Fatalf("pause de %v hors de [%v, %v]", d, low, high)
		}
	}
	if game.perHour != cfg.Progression.Plausibility.MaxRequestsPerHour || game.perHour == 0 {
		t.Errorf("limite horaire %d", game.perHour)
	}
}

// Des réglages incomplets sont refusés plutôt que remplacés par une valeur écrite ici.
func TestNewGameRefusesIncompleteBalance(t *testing.T) {
	cases := map[string]func(*balance.Config){
		"sans pistolet": func(c *balance.Config) { delete(c.Weapons.Weapons, "PISTOL") },
		"pause inversée": func(c *balance.Config) {
			c.Raw["spawn.json"] = json.RawMessage(`{"next_group_delay_s":{"min":40,"max":20}}`)
		},
		"vie du joueur absente": func(c *balance.Config) { c.Raw["player.json"] = json.RawMessage(`{}`) },
	}
	for name, breakIt := range cases {
		t.Run(name, func(t *testing.T) {
			cfg, _ := loadGame(t)
			breakIt(cfg)
			if _, err := NewGame(cfg); err == nil {
				t.Error("réglages acceptés")
			}
		})
	}
}
