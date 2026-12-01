package progression

import (
	"slices"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/balance"
)

// fromRepo construit la table à partir des fichiers balance/ du dépôt.
func fromRepo(t *testing.T) *Table {
	t.Helper()
	cfg, err := balance.Load("../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	levels := map[string]int{}
	for name, weapon := range cfg.Weapons.Weapons {
		levels[name] = weapon.UnlockLevel
	}
	return New(cfg.Progression.XPPerLevelFactor, cfg.Progression.MaxLevel, levels)
}

// Vecteurs propres au serveur, autour de chaque seuil : expérience cumulée, niveau, total
// à atteindre pour le niveau suivant (0 = absent au niveau maximal).
var vectors = []struct {
	xp   int64
	lvl  int
	next int64
}{
	{-5, 1, 300}, {0, 1, 300}, {299, 1, 300},
	{300, 2, 900}, {899, 2, 900},
	{900, 3, 1800}, {1240, 3, 1800}, {1799, 3, 1800},
	{1800, 4, 3000}, {2999, 4, 3000}, {3000, 5, 4500},
	{8399, 7, 8400}, {8400, 8, 10800},
	{13500, 10, 16500}, {57000, 20, 63000},
	{121799, 28, 121800}, {121800, 29, 130500}, {130499, 29, 130500},
	{130500, 30, 0}, {1_000_000_000, 30, 0},
}

func TestLevelVectors(t *testing.T) {
	table := fromRepo(t)
	for _, v := range vectors {
		level := table.Level(v.xp)
		next, ok := table.NextLevelXP(level)
		if level != v.lvl || next != v.next || ok != (v.next != 0) {
			t.Errorf("xp %d : niveau %d, suivant %d (%v) ; attendu niveau %d, suivant %d",
				v.xp, level, next, ok, v.lvl, v.next)
		}
	}
}

// Même table que core/Tests~/Player/ProgressionTests.cs
// (Cumulative_xp_thresholds_follow_300_times_n) : niveau, expérience cumulée pour l'atteindre.
func TestCumulativeThresholdsMatchCore(t *testing.T) {
	table := fromRepo(t)
	shared := []struct {
		level   int
		totalXP int64
	}{{1, 0}, {2, 300}, {3, 900}, {4, 1800}, {5, 3000}, {8, 8400}, {30, 130500}}
	for _, v := range shared {
		if got := table.TotalXP(v.level); got != v.totalXP || table.Level(v.totalXP) != v.level {
			t.Errorf("niveau %d : seuil %d et niveau %d à ce seuil, attendu %d", v.level, got, table.Level(v.totalXP), v.totalXP)
		}
		if v.level > 1 {
			below, step := table.Level(v.totalXP-1), v.totalXP-table.TotalXP(v.level-1)
			if below != v.level-1 || step != int64(300*(v.level-1)) {
				t.Errorf("niveau %d : niveau %d un point avant, palier de %d points", v.level, below, step)
			}
		}
	}
}

func TestThresholdsAre300TimesN(t *testing.T) {
	table := fromRepo(t)
	if table.MaxLevel() != 30 {
		t.Fatalf("niveau maximal = %d, attendu 30", table.MaxLevel())
	}
	for n := 1; n < table.MaxLevel(); n++ {
		if step := table.TotalXP(n+1) - table.TotalXP(n); step != int64(300*n) {
			t.Errorf("du niveau %d au niveau %d : %d points, attendu %d", n, n+1, step, 300*n)
		}
	}
	if table.TotalXP(0) != 0 || table.TotalXP(31) != table.TotalXP(30) {
		t.Errorf("TotalXP ne ramène pas un niveau hors bornes dans [1, 30]")
	}
}

func TestUnlockedWeapons(t *testing.T) {
	table := fromRepo(t)
	cases := map[int][]string{
		1:  {"PISTOL"},
		2:  {"PISTOL"},
		3:  {"PISTOL", "ASSAULT_RIFLE"},
		7:  {"PISTOL", "ASSAULT_RIFLE"},
		8:  {"PISTOL", "ASSAULT_RIFLE", "SNIPER_RIFLE"},
		30: {"PISTOL", "ASSAULT_RIFLE", "SNIPER_RIFLE"},
	}
	for level, want := range cases {
		if got := table.UnlockedWeapons(level); !slices.Equal(got, want) {
			t.Errorf("niveau %d : %v, attendu %v", level, got, want)
		}
	}
	if got := New(300, 30, nil).UnlockedWeapons(5); got == nil || len(got) != 0 {
		t.Errorf("sans arme : %v, attendu une liste vide non nulle (JSON [])", got)
	}
}
