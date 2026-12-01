package encounter

import (
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// group est la composition des tests : un robot de chaque type, 470 points de vie.
func group(pickups ...spawn.Pickup) Composition {
	return Composition{ThreatLevel: 3, Pickups: pickups, Robots: []spawn.Robot{
		{RobotID: 1, Type: "SOLDIER"}, {RobotID: 2, Type: "SCOUT"}, {RobotID: 3, Type: "BRUTE"}, {RobotID: 4, Type: "MARKSMAN"},
	}}
}

// honest est un résumé honnête à la limite de chaque contrôle pour un joueur au pistolet
// seul (20 dégâts, 3 tirs/s, point faible ×2 : 40 par balle, 120 par seconde) :
// 3 + 1 + 7 + 2 = 13 balles, et 470 × 1000 ÷ 120 = 3916,67 soit 3917 ms au moins.
func honest() Summary {
	return Summary{DurationMs: 3917, ShotsFired: 13, DamageTaken: 38, Kills: []Kill{
		{RobotID: 2, Weapon: "PISTOL", WeakPoint: true, AtMs: 0},
		{RobotID: 1, Weapon: "PISTOL", AtMs: 1200},
		{RobotID: 4, Weapon: "PISTOL", AtMs: 1200}, // deux kills au même instant : admis
		{RobotID: 3, Weapon: "PISTOL", WeakPoint: true, AtMs: 3917},
	}}
}

func TestHonestSummaryAtEveryLimitIsPlausible(t *testing.T) {
	f := newFixture(t)
	pistol := []string{"PISTOL"}
	if v := CheckPlausibility(f.Balance, group(), honest(), pistol, 3917); v != nil {
		t.Errorf("résumé honnête à la limite rejeté : %+v", v)
	}
	// Aucun kill : rien à vérifier que la durée écoulée, même sans arme.
	if v := CheckPlausibility(f.Balance, group(), Summary{DurationMs: 500, Died: true}, nil, 500); v != nil {
		t.Errorf("résumé sans kill rejeté : %+v", v)
	}
	// Groupe partiel : la durée minimale ne compte que les robots détruits (40 ÷ 120 = 334 ms).
	partial := Summary{DurationMs: 334, ShotsFired: 1, Died: true, Kills: []Kill{{RobotID: 2, Weapon: "PISTOL", AtMs: 334}}}
	if v := CheckPlausibility(f.Balance, group(), partial, pistol, 5000); v != nil {
		t.Errorf("groupe partiel rejeté : %+v", v)
	}
	// Arme la plus forte : avec le fusil d'assaut débloqué (14 × 9 × 2 = 252 par seconde),
	// 470 points de vie tombent en 1866 ms au moins, même si les kills sont au pistolet.
	rifle := honest()
	rifle.DurationMs, rifle.Kills[3].AtMs = 1866, 1866
	if v := CheckPlausibility(f.Balance, group(), rifle, []string{"PISTOL", "ASSAULT_RIFLE"}, 1866); v != nil {
		t.Errorf("durée minimale au fusil d'assaut rejetée : %+v", v)
	}
	// Arme prêtée par la caisse de la rencontre : fusil de précision, 240 par balle au point
	// faible. Soldat, Éclaireur, Tireur d'élite : 1 balle ; Brute : 2 balles.
	crate := spawn.Pickup{PickupID: 1, Type: "WEAPON_CRATE", Weapon: "SNIPER_RIFLE"}
	loaned := honest()
	loaned.ShotsFired = 5
	loaned.DurationMs, loaned.Kills[3].AtMs = 2798, 2798 // 470 000 ÷ 168 = 2797,6
	for i := range loaned.Kills {
		loaned.Kills[i].Weapon = "SNIPER_RIFLE"
	}
	if v := CheckPlausibility(f.Balance, group(crate), loaned, pistol, 2798); v != nil {
		t.Errorf("kills à l'arme prêtée rejetés : %+v", v)
	}
	loaned.ShotsFired = 4
	if v := CheckPlausibility(f.Balance, group(crate), loaned, pistol, 2798); v == nil || v.Rule != RuleShotsFired {
		t.Errorf("4 balles de précision pour 5 nécessaires : %+v", v)
	}
}

// Un résumé falsifié est rejeté : un cas par contrôle, chacun à un cheveu du résumé honnête.
func TestForgedSummariesAreRejected(t *testing.T) {
	f := newFixture(t)
	cases := []struct {
		label   string
		forge   func(*Summary)
		elapsed int64
		want    string
	}{
		{"kills en trop", func(s *Summary) { s.Kills = append(s.Kills, Kill{RobotID: 5, Weapon: "PISTOL", AtMs: 3917}) }, 3917, RuleKillCount},
		{"robot inexistant", func(s *Summary) { s.Kills[1].RobotID = 5 }, 3917, RuleUnknownRobot},
		{"robot d'identifiant nul", func(s *Summary) { s.Kills[0].RobotID = 0 }, 3917, RuleUnknownRobot},
		{"robot détruit deux fois", func(s *Summary) { s.Kills[2].RobotID = 2 }, 3917, RuleDuplicateRobot},
		{"arme non débloquée", func(s *Summary) { s.Kills[3].Weapon = "ASSAULT_RIFLE" }, 3917, RuleWeaponLocked},
		{"arme de précision sans caisse", func(s *Summary) { s.Kills[0].Weapon = "SNIPER_RIFLE" }, 3917, RuleWeaponLocked},
		{"kill après la fin", func(s *Summary) { s.Kills[3].AtMs = 3918 }, 3918, RuleKillTime},
		{"instants décroissants", func(s *Summary) { s.Kills[2].AtMs = 1199 }, 3917, RuleKillTime},
		{"trop peu de tirs", func(s *Summary) { s.ShotsFired = 12 }, 3917, RuleShotsFired},
		{"aucun tir", func(s *Summary) { s.ShotsFired = 0 }, 3917, RuleShotsFired},
		{"durée trop courte", func(s *Summary) { s.DurationMs, s.Kills[3].AtMs = 3916, 3916 }, 3917, RuleMinDuration},
		{"durée supérieure au temps écoulé", func(*Summary) {}, 3916, RuleElapsed},
	}
	for _, tc := range cases {
		summary := honest()
		tc.forge(&summary)
		v := CheckPlausibility(f.Balance, group(), summary, []string{"PISTOL"}, tc.elapsed)
		if v == nil || v.Rule != tc.want || len(v.Detail) == 0 {
			t.Errorf("%s : %+v, attendu la règle %s", tc.label, v, tc.want)
		}
	}
}
