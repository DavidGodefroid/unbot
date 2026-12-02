package encounter

import (
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// group est la composition des tests : un robot de chaque type, 470 points de vie.
func group() Composition {
	return Composition{Robots: []spawn.Robot{
		{RobotID: 1, Type: "SOLDIER"}, {RobotID: 2, Type: "SCOUT"}, {RobotID: 3, Type: "BRUTE"}, {RobotID: 4, Type: "MARKSMAN"},
	}}
}

// with rend les mêmes armes pour chaque kill du résumé : aucun déblocage en cours de combat.
func with(summary Summary, weapons ...string) [][]string {
	out := make([][]string, len(summary.Kills))
	for i := range out {
		out[i] = weapons
	}
	return out
}

// honest est un résumé honnête à la limite de chaque contrôle pour un joueur au pistolet
// seul (20 dégâts, 3 tirs/s, point faible ×2 : 40 par balle, un tir tous les 333,33 ms) :
// 3 + 1 + 7 + 2 = 13 balles, la première à l'instant zéro, donc 12 intervalles soit
// 4000 ms, moins les 100 ms de tolérance de cadence.
func honest() Summary {
	return Summary{DurationMs: 3900, ShotsFired: 13, DamageTaken: 38, Kills: []Kill{
		{RobotID: 2, Weapon: "PISTOL", WeakPoint: true, AtMs: 0},
		{RobotID: 1, Weapon: "PISTOL", AtMs: 1200},
		{RobotID: 4, Weapon: "PISTOL", AtMs: 1200}, // deux kills au même instant : admis
		{RobotID: 3, Weapon: "PISTOL", WeakPoint: true, AtMs: 3900},
	}}
}

func TestHonestSummaryAtEveryLimitIsPlausible(t *testing.T) {
	f := newFixture(t)
	if v := CheckPlausibility(f.Balance, group(), honest(), with(honest(), "PISTOL"), 3900); v != nil {
		t.Errorf("résumé honnête à la limite rejeté : %+v", v)
	}
	// Aucun kill : rien à vérifier que la durée écoulée, même sans arme.
	if v := CheckPlausibility(f.Balance, group(), Summary{DurationMs: 500, Died: true}, nil, 500); v != nil {
		t.Errorf("résumé sans kill rejeté : %+v", v)
	}
	// Groupe partiel : seuls les robots détruits comptent. Un Éclaireur tombe d'une balle,
	// à l'instant zéro.
	partial := Summary{ShotsFired: 1, Died: true, Kills: []Kill{{RobotID: 2, Weapon: "PISTOL"}}}
	if v := CheckPlausibility(f.Balance, group(), partial, with(partial, "PISTOL"), 5000); v != nil {
		t.Errorf("groupe partiel rejeté : %+v", v)
	}
	// Arme la plus forte : avec le fusil d'assaut débloqué (14 × 9 × 2 = 252 par seconde),
	// même si les kills sont au pistolet. 470 points de vie demandent 470 ÷ 0,252 = 1865,1 ms
	// de tir, dont 499 de changement d'arme et 100 de tolérance sont déduits : 1267 ms.
	rifle := honest()
	rifle.DurationMs, rifle.Kills[3].AtMs = 1267, 1267
	if v := CheckPlausibility(f.Balance, group(), rifle, with(rifle, "PISTOL", "ASSAULT_RIFLE"), 1267); v != nil {
		t.Errorf("durée minimale au fusil d'assaut rejetée : %+v", v)
	}
	rifle.DurationMs, rifle.Kills[3].AtMs = 1266, 1266
	if v := CheckPlausibility(f.Balance, group(), rifle, with(rifle, "PISTOL", "ASSAULT_RIFLE"), 1266); v == nil || v.Rule != RuleMinDuration {
		t.Errorf("470 points de vie en 1266 ms au fusil d'assaut : %+v", v)
	}
	// Arme prêtée par la caisse : fusil de précision, 240 par balle au point faible. Soldat,
	// Éclaireur, Tireur d'élite : 1 balle ; Brute : 2 balles. 470 points de vie
	// demandent deux balles de précision, tirées à 1428,57 ms d'écart : 1329 ms avec la
	// tolérance (une seule ne laisse que 240 + cinq balles de pistolet, soit 440).
	loaned := honest()
	loaned.ShotsFired = 5
	loaned.DurationMs, loaned.Kills[3].AtMs = 1329, 1329
	for i := range loaned.Kills {
		loaned.Kills[i].Weapon = "SNIPER_RIFLE"
	}
	if v := CheckPlausibility(f.Balance, group(), loaned, with(loaned, "PISTOL", "SNIPER_RIFLE"), 1329); v != nil {
		t.Errorf("kills à l'arme prêtée rejetés : %+v", v)
	}
	loaned.ShotsFired = 4
	if v := CheckPlausibility(f.Balance, group(), loaned, with(loaned, "PISTOL", "SNIPER_RIFLE"), 1329); v == nil || v.Rule != RuleShotsFired {
		t.Errorf("4 balles de précision pour 5 nécessaires : %+v", v)
	}
}

// B2 : le minimum de tirs d'un robot se calcule avec la meilleure arme disponible, pas
// avec celle du kill. Une Brute (250) tombe en une balle de précision au point faible
// (240) et une balle de pistolet.
func TestMinimumShotsUseTheBestAvailableWeapon(t *testing.T) {
	f := newFixture(t)
	brute := Summary{DurationMs: 600, ShotsFired: 2, Kills: []Kill{{RobotID: 3, Weapon: "PISTOL", AtMs: 600}}}
	if v := CheckPlausibility(f.Balance, group(), brute, with(brute, "PISTOL", "SNIPER_RIFLE"), 600); v != nil {
		t.Errorf("Brute en deux tirs, kill au pistolet, fusil de précision disponible : %+v", v)
	}
	// Au pistolet seul, il en faut sept.
	if v := CheckPlausibility(f.Balance, group(), brute, with(brute, "PISTOL"), 600); v == nil || v.Rule != RuleShotsFired || v.Detail["min_shots"] != int64(7) {
		t.Errorf("Brute en deux tirs au pistolet seul : %+v", v)
	}
	// Une arme débloquée par un kill ne sert qu'aux suivants : avant le premier kill, le
	// joueur n'a que le pistolet, la Brute demande sept tirs.
	later := [][]string{{"PISTOL"}}
	if v := CheckPlausibility(f.Balance, group(), brute, later, 600); v == nil || v.Rule != RuleShotsFired {
		t.Errorf("arme débloquée après le kill : %+v", v)
	}
}

// Point 5 : la première balle part à l'instant zéro. Trois Éclaireurs au pistolet, une
// balle chacun à 300, 633 et 966 ms : deux intervalles de 333 ms, pas trois.
func TestFireRateCountsIntervalsBetweenShots(t *testing.T) {
	f := newFixture(t)
	scouts := Composition{Robots: []spawn.Robot{{RobotID: 1, Type: "SCOUT"}, {RobotID: 2, Type: "SCOUT"}, {RobotID: 3, Type: "SCOUT"}}}
	summary := Summary{DurationMs: 966, ShotsFired: 3, Kills: []Kill{
		{RobotID: 1, Weapon: "PISTOL", WeakPoint: true, AtMs: 300},
		{RobotID: 2, Weapon: "PISTOL", WeakPoint: true, AtMs: 633},
		{RobotID: 3, Weapon: "PISTOL", WeakPoint: true, AtMs: 966},
	}}
	if v := CheckPlausibility(f.Balance, scouts, summary, with(summary, "PISTOL"), 966); v != nil {
		t.Errorf("trois Éclaireurs à 300, 633 et 966 ms : %+v", v)
	}
	// Trois balles de pistolet demandent 666,67 ms : 567 ms avec la tolérance, pas 566.
	for duration, want := range map[int64]string{567: "", 566: RuleMinDuration} {
		summary.DurationMs = duration
		for i := range summary.Kills {
			summary.Kills[i].AtMs = min(summary.Kills[i].AtMs, duration)
		}
		v := CheckPlausibility(f.Balance, scouts, summary, with(summary, "PISTOL"), 966)
		if (v == nil) != (want == "") || (v != nil && v.Rule != want) {
			t.Errorf("trois Éclaireurs en %d ms : %+v, attendu %q", duration, v, want)
		}
	}
	// La cadence compte les tirs robot par robot : un Soldat (100) et une Brute (250)
	// demandent 3 + 7 balles de pistolet, soit neuf intervalles (3000 ms), alors que
	// 350 points de vie tiendraient en neuf balles et huit intervalles.
	pair := Summary{DurationMs: 2900, ShotsFired: 10, Kills: []Kill{{RobotID: 1, Weapon: "PISTOL"}, {RobotID: 3, Weapon: "PISTOL", AtMs: 2900}}}
	if v := CheckPlausibility(f.Balance, group(), pair, with(pair, "PISTOL"), 2900); v != nil {
		t.Errorf("Soldat et Brute en dix balles et neuf intervalles : %+v", v)
	}
	pair.DurationMs, pair.Kills[1].AtMs = 2899, 2899
	if v := CheckPlausibility(f.Balance, group(), pair, with(pair, "PISTOL"), 2899); v == nil || v.Rule != RuleFireRate || v.Detail["min_duration_ms"] != int64(2900) {
		t.Errorf("dix balles de pistolet en 2899 ms : %+v", v)
	}
}

// Borne haute des tirs : pas plus que la cadence des armes disponibles n'en permet dans
// la durée, plus un chargeur. Le dernier élément des armes liste celles de la fin du combat.
func TestShotsAreBoundedByTheFireRate(t *testing.T) {
	f := newFixture(t)
	final := func(summary Summary, weapons ...string) [][]string {
		return append(with(summary, "PISTOL"), weapons)
	}
	// Pistolet seul, 3900 ms : 1 + ⌊4000 ÷ 333,33⌋ = 13 tirs, plus un chargeur de 12.
	sprayed := honest()
	sprayed.ShotsFired = 25
	if v := CheckPlausibility(f.Balance, group(), sprayed, final(sprayed, "PISTOL"), 3900); v != nil {
		t.Errorf("25 tirs de pistolet en 3900 ms : %+v", v)
	}
	sprayed.ShotsFired = 26
	if v := CheckPlausibility(f.Balance, group(), sprayed, final(sprayed, "PISTOL"), 3900); v == nil || v.Rule != RuleShotsExcess || v.Detail["max_shots"] != int64(25) {
		t.Errorf("26 tirs de pistolet en 3900 ms : %+v", v)
	}
	// Avec le fusil d'assaut à la fin du combat : 13 + (1 + ⌊4000 ÷ 111,11⌋ = 37) + 30.
	sprayed.ShotsFired = 80
	if v := CheckPlausibility(f.Balance, group(), sprayed, final(sprayed, "PISTOL", "ASSAULT_RIFLE"), 3900); v != nil {
		t.Errorf("80 tirs avec le fusil d'assaut : %+v", v)
	}
	sprayed.ShotsFired = 81
	if v := CheckPlausibility(f.Balance, group(), sprayed, final(sprayed, "PISTOL", "ASSAULT_RIFLE"), 3900); v == nil || v.Rule != RuleShotsExcess {
		t.Errorf("81 tirs avec le fusil d'assaut : %+v", v)
	}
	// Sans kill : la borne vaut aussi, sur les armes de la fin du combat. 10 s de pistolet.
	missed := Summary{DurationMs: 10000, ShotsFired: 43}
	if v := CheckPlausibility(f.Balance, group(), missed, [][]string{{"PISTOL"}}, 10000); v != nil {
		t.Errorf("43 tirs manqués en 10 s : %+v", v)
	}
	missed.ShotsFired = 44
	if v := CheckPlausibility(f.Balance, group(), missed, [][]string{{"PISTOL"}}, 10000); v == nil || v.Rule != RuleShotsExcess {
		t.Errorf("44 tirs manqués en 10 s : %+v", v)
	}
	missed.ShotsFired = 1 << 40
	if v := CheckPlausibility(f.Balance, group(), missed, [][]string{{"PISTOL", "ASSAULT_RIFLE", "SNIPER_RIFLE"}}, 10000); v == nil || v.Rule != RuleShotsExcess {
		t.Errorf("mille milliards de tirs : %+v", v)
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
		{"kills en trop", func(s *Summary) { s.Kills = append(s.Kills, Kill{RobotID: 5, Weapon: "PISTOL", AtMs: 3900}) }, 3900, RuleKillCount},
		{"robot inexistant", func(s *Summary) { s.Kills[1].RobotID = 5 }, 3900, RuleUnknownRobot},
		{"robot d'identifiant nul", func(s *Summary) { s.Kills[0].RobotID = 0 }, 3900, RuleUnknownRobot},
		{"robot détruit deux fois", func(s *Summary) { s.Kills[2].RobotID = 2 }, 3900, RuleDuplicateRobot},
		{"arme non débloquée", func(s *Summary) { s.Kills[3].Weapon = "ASSAULT_RIFLE" }, 3900, RuleWeaponLocked},
		{"arme de précision sans caisse", func(s *Summary) { s.Kills[0].Weapon = "SNIPER_RIFLE" }, 3900, RuleWeaponLocked},
		{"kill après la fin", func(s *Summary) { s.Kills[3].AtMs = 3901 }, 3901, RuleKillTime},
		{"instants décroissants", func(s *Summary) { s.Kills[2].AtMs = 1199 }, 3900, RuleKillTime},
		{"trop peu de tirs", func(s *Summary) { s.ShotsFired = 12 }, 3900, RuleShotsFired},
		{"aucun tir", func(s *Summary) { s.ShotsFired = 0 }, 3900, RuleShotsFired},
		// 470 points de vie : 12 balles de 40, onze intervalles, 3666,67 ms moins la tolérance.
		{"durée trop courte pour la vie retirée", func(s *Summary) { s.DurationMs, s.Kills[3].AtMs = 3566, 3566 }, 3900, RuleMinDuration},
		{"durée trop courte pour les tirs", func(s *Summary) { s.DurationMs, s.Kills[3].AtMs = 3899, 3899 }, 3900, RuleFireRate},
		{"durée supérieure au temps écoulé", func(*Summary) {}, 3900 - elapsedToleranceMs - 1, RuleElapsed},
	}
	for _, tc := range cases {
		summary := honest()
		tc.forge(&summary)
		v := CheckPlausibility(f.Balance, group(), summary, with(summary, "PISTOL"), tc.elapsed)
		if v == nil || v.Rule != tc.want || len(v.Detail) == 0 {
			t.Errorf("%s : %+v, attendu la règle %s", tc.label, v, tc.want)
		}
	}
	// Point 10 : l'émission est une borne, avec une tolérance d'horloge de deux secondes.
	if v := CheckPlausibility(f.Balance, group(), honest(), with(honest(), "PISTOL"), 3900-elapsedToleranceMs); v != nil {
		t.Errorf("durée égale au temps écoulé plus la tolérance : %+v", v)
	}
}
