package score

import (
	"math"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/progression"
)

func loadConfig(t *testing.T) *balance.Config {
	t.Helper()
	cfg, err := balance.Load("../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	return cfg
}

func withKills(rules Rules, kills int) *Streak {
	streak := &Streak{}
	for range kills {
		streak.RegisterKill(rules, "SCOUT")
	}
	return streak
}

// Tables de core/Tests~/Player/StreakScoreTests.cs, reprises telles quelles.
func TestStreakVectors(t *testing.T) {
	rules := NewRules(loadConfig(t))

	// Multiplier_gains_10_percent_per_robot_destroyed_and_caps_at_3.
	multipliers := map[int]float64{0: 1.0, 1: 1.1, 2: 1.2, 3: 1.3, 10: 2.0, 19: 2.9, 20: 3.0, 21: 3.0, 500: 3.0}
	for kills, want := range multipliers {
		if got := rules.Multiplier(withKills(rules, kills).Kills); got != want {
			t.Errorf("multiplicateur après %d robots = %v, attendu %v", kills, got, want)
		}
	}

	// First_robot_of_a_streak_scores_its_points_times_1.
	for robot, want := range map[string]int{"SCOUT": 10, "SOLDIER": 25, "BRUTE": 60, "MARKSMAN": 100} {
		streak := &Streak{}
		if got := streak.RegisterKill(rules, robot); got != want || streak.Kills != 1 || streak.Score != int64(want) {
			t.Errorf("premier robot %s : %d points, série %+v ; attendu %d", robot, got, streak, want)
		}
	}

	// Points_are_multiplied_by_the_current_streak : arrondi au plus proche, la demie vers le haut.
	points := []struct {
		already int
		robot   string
		want    int
	}{
		{1, "SCOUT", 11},       // 10 × 1,1
		{1, "SOLDIER", 28},     // 25 × 1,1 = 27,5
		{1, "BRUTE", 66},       // 60 × 1,1
		{1, "MARKSMAN", 110},   // 100 × 1,1
		{2, "SOLDIER", 30},     // 25 × 1,2
		{3, "SOLDIER", 33},     // 25 × 1,3 = 32,5
		{7, "BRUTE", 102},      // 60 × 1,7
		{19, "SOLDIER", 73},    // 25 × 2,9 = 72,5
		{20, "SCOUT", 30},      // 10 × 3
		{20, "SOLDIER", 75},    // 25 × 3
		{20, "BRUTE", 180},     // 60 × 3
		{20, "MARKSMAN", 300},  // 100 × 3
		{200, "MARKSMAN", 300}, // jamais plus de ×3
	}
	for _, tc := range points {
		if got := withKills(rules, tc.already).RegisterKill(rules, tc.robot); got != tc.want {
			t.Errorf("%s après %d robots : %d points, attendu %d", tc.robot, tc.already, got, tc.want)
		}
	}

	// Streak_score_adds_up_the_points_scored : 10 + 28 + 72 + 130.
	streak := &Streak{}
	for _, robot := range []string{"SCOUT", "SOLDIER", "BRUTE", "MARKSMAN"} {
		streak.RegisterKill(rules, robot)
	}
	if streak.Score != 240 || streak.Kills != 4 {
		t.Errorf("série %+v, attendu 240 points en 4 robots", streak)
	}
}

// Points_saturate_instead_of_overflowing_with_an_absurd_rate, appliqué aux points d'un kill.
func TestKillPointsSaturate(t *testing.T) {
	cfg := loadConfig(t)
	cfg.Player.Streak.MaxMultiplier = 3
	scout := cfg.Robots.Robots["SCOUT"]
	scout.Points = math.MaxInt32
	cfg.Robots.Robots["SCOUT"] = scout
	if got := NewRules(cfg).KillPoints("SCOUT", 20); got != math.MaxInt32 {
		t.Errorf("points = %d, attendu la saturation à %d", got, math.MaxInt32)
	}
	if got := ToScaled(0.3); got != 3000 {
		t.Errorf("0,3 en dix-millièmes = %d", got)
	}
}

// Tables de core/Tests~/Player/ProgressionTests.cs.
func TestProgressionVectors(t *testing.T) {
	cfg := loadConfig(t)
	rules := NewRules(cfg)
	unlocks := map[string]int{}
	for name, weapon := range cfg.Weapons.Weapons {
		unlocks[name] = weapon.UnlockLevel
	}
	table := progression.New(cfg.Progression.XPPerLevelFactor, cfg.Progression.MaxLevel, unlocks)

	// Cumulative_xp_thresholds_follow_300_times_n.
	for level, total := range map[int]int64{1: 0, 2: 300, 3: 900, 4: 1800, 5: 3000, 8: 8400, 30: 130500} {
		if table.TotalXP(level) != total || table.Level(total) != level || (level > 1 && table.Level(total-1) != level-1) {
			t.Errorf("niveau %d : seuil %d, niveau à ce seuil %d", level, table.TotalXP(level), table.Level(total))
		}
	}
	// Xp_gained_equals_points_scored, Level_2_is_reached_at_exactly_300_xp, Several_levels…
	if rules.XP(28) != 28 || rules.XP(0) != 0 {
		t.Errorf("expérience pour 28 points = %d", rules.XP(28))
	}
	if table.Level(AddXP(0, rules.XP(299))) != 1 || table.Level(AddXP(299, rules.XP(1))) != 2 || table.Level(rules.XP(1800)) != 4 {
		t.Error("seuils des niveaux 2 et 4 mal placés")
	}
	// Assault_rifle_unlocks_at_level_3, Sniper_rifle_unlocks_at_level_8.
	for xp, want := range map[int64]int{899: 1, 900: 2, 8399: 2, 8400: 3} {
		if got := len(table.UnlockedWeapons(table.Level(xp))); got != want {
			t.Errorf("%d armes débloquées avec %d points d'expérience, attendu %d", got, xp, want)
		}
	}
	// Level_never_exceeds_30 et Total_xp_saturates_instead_of_overflowing.
	if total := AddXP(AddXP(130499, rules.XP(1)), rules.XP(1000000)); total != 1130500 || table.Level(total) != 30 || table.Level(99999999) != 30 {
		t.Errorf("total %d, niveau %d", total, table.Level(total))
	}
	if total := AddXP(math.MaxInt64-5, rules.XP(10)); total != math.MaxInt64 || table.Level(total) != 30 {
		t.Errorf("le total ne sature pas : %d", total)
	}

	// Fractional_xp_per_point_is_rounded_half_up_in_integer_arithmetic : xp_per_point = 1,5.
	cfg.Progression.XPPerPoint = 1.5
	fractional := NewRules(cfg)
	for points, want := range map[int]int64{0: 0, 1: 2, 10: 15, 25: 38, 28: 42, 33: 50, 300: 450} {
		if got := fractional.XP(points); got != want {
			t.Errorf("expérience pour %d points à 1,5 = %d, attendu %d", points, got, want)
		}
	}
}
