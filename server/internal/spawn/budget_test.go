package spawn

import (
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/balance"
)

// loadConfig lit le dossier balance/ du dépôt.
func loadConfig(t *testing.T) *balance.Config {
	t.Helper()
	cfg, err := balance.Load("../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	return cfg
}

// Table de SpawnBudgetTests.Area_tiers (core/Tests~/Spawning/SpawnBudgetTests.cs).
func TestTierFor(t *testing.T) {
	tiers := loadConfig(t).Spawn.AreaTiers
	cases := []struct {
		area                  float32
		base, minBots, maxBot int
	}{
		{0, 3, 2, 3}, {19.9, 3, 2, 3}, {20, 6, 4, 6}, {100, 6, 4, 6}, {100.1, 10, 6, 12}, {5000, 10, 6, 12},
	}
	for _, tc := range cases {
		tier := TierFor(tiers, tc.area)
		if tier.BaseBudget != tc.base || tier.MinRobots != tc.minBots || tier.MaxRobots != tc.maxBot {
			t.Errorf("surface %v : palier %+v, attendu base %d, de %d à %d robots", tc.area, tier, tc.base, tc.minBots, tc.maxBot)
		}
	}
	// Un palier sans borne avant le dernier arrête la recherche, comme en C#.
	open := []balance.AreaTier{{BaseBudget: 1}, {BaseBudget: 2}}
	if got := TierFor(open, 1e6).BaseBudget; got != 1 {
		t.Errorf("palier sans borne en tête : base %d, attendu 1", got)
	}
}

// Table de SpawnBudgetTests.Budget_vectors, reprise telle quelle, ligne pour ligne :
// base, menace, niveau, groupes détruits dans la série, joueurs → budget.
func TestBudgetVectors(t *testing.T) {
	factors := loadConfig(t).Spawn.BudgetFactors
	vectors := [][6]int{
		// Aucun facteur.
		{3, 1, 0, 0, 1, 3},
		{6, 1, 0, 0, 1, 6},
		{10, 1, 0, 0, 1, 10},
		// Menace seule : +15 % par niveau au-dessus de 1.
		{6, 2, 0, 0, 1, 6}, // 6,9
		{6, 3, 0, 0, 1, 7}, // 7,8
		{6, 5, 0, 0, 1, 9}, // 9,6
		// Niveau seul : +5 % par niveau, plafonné à 20.
		{6, 1, 1, 0, 1, 6},   // 6,3
		{6, 1, 3, 0, 1, 6},   // 6,9
		{10, 1, 4, 0, 1, 12}, // 12 juste
		{6, 1, 20, 0, 1, 12}, // 12 juste
		{6, 1, 21, 0, 1, 12},
		{6, 1, 30, 0, 1, 12},
		// Groupes détruits seuls : +10 % par groupe, plafonné à 10.
		{6, 1, 0, 3, 1, 7},   // 7,8
		{6, 1, 0, 10, 1, 12}, // 12 juste
		{6, 1, 0, 11, 1, 12},
		{6, 1, 0, 12, 1, 12},
		// Joueurs seuls : +60 % par joueur en plus.
		{6, 1, 0, 0, 2, 9},   // 9,6
		{6, 1, 0, 0, 3, 13},  // 13,2
		{6, 1, 0, 0, 4, 16},  // 16,8
		{10, 1, 0, 0, 2, 16}, // 16 juste
		// Facteurs combinés.
		{3, 1, 1, 0, 1, 3},      // 3,15
		{10, 1, 1, 0, 1, 10},    // 10,5
		{10, 2, 1, 0, 1, 12},    // 12,075
		{3, 2, 5, 1, 1, 4},      // 4,74375
		{6, 3, 1, 0, 1, 8},      // 8,19
		{6, 2, 12, 3, 3, 31},    // 31,5744
		{10, 3, 7, 4, 2, 39},    // 39,312
		{3, 5, 20, 10, 1, 19},   // 19,2
		{10, 5, 20, 10, 4, 179}, // 179,2 : maximum
		{10, 5, 30, 12, 4, 179}, //
		{10, 1, 5, 8, 4, 63},    // produit exact entier : 63 (62,99999999999999 en double)
		{10, 1, 10, 5, 4, 63},   // idem
		{3, 1, 13, 0, 1, 4},     // 4,95 : juste sous un entier
		{10, 2, 20, 10, 2, 73},  // 73,6
		{6, 4, 20, 5, 4, 73},    // 73,08 : juste au-dessus
	}
	for _, v := range vectors {
		got, err := Budget(factors, v[0], v[1], v[2], v[3], v[4])
		if err != nil || got != v[5] {
			t.Errorf("Budget(base %d, menace %d, niveau %d, groupes %d, joueurs %d) = %d, %v ; attendu %d", v[0], v[1], v[2], v[3], v[4], got, err, v[5])
		}
	}
}

// SpawnBudgetTests.Next_group_is_stronger… et Invalid_inputs_are_rejected.
func TestBudgetGrowsWithStreakAndRejectsInvalidInputs(t *testing.T) {
	factors := loadConfig(t).Spawn.BudgetFactors
	previous, _ := Budget(factors, 10, 1, 1, 0, 1)
	for groups := 1; groups <= 10; groups++ {
		budget, err := Budget(factors, 10, 1, 1, groups, 1)
		if err != nil || budget <= previous {
			t.Errorf("%d groupes détruits : budget %d après %d (%v)", groups, budget, previous, err)
		}
		previous = budget
	}
	for _, v := range [][4]int{{0, 1, 0, 1}, {1, -1, 0, 1}, {1, 1, -1, 1}, {1, 1, 0, 0}} {
		if _, err := Budget(factors, 6, v[0], v[1], v[2], v[3]); err == nil {
			t.Errorf("entrée %v acceptée", v)
		}
	}
	if _, err := Budget(factors, 1<<40, 5, 20, 10, 4); err == nil {
		t.Error("budget démesuré accepté")
	}
}
