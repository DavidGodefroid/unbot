package spawn

import (
	"math"
	"slices"
	"strings"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/pcg"
)

func types(robots []Robot) string {
	names := make([]string, len(robots))
	for i, robot := range robots {
		names[i] = robot.Type
	}
	return strings.Join(names, " ")
}

// Table de ReferenceTests.Encounter_vectors_with_the_reference_generator
// (core/Tests~/Spawning/ReferenceTests.cs), reprise telle quelle : pistolet seul débloqué.
// Graine, surface, menace, niveau, groupes détruits, joueurs → robots dans l'ordre des
// identifiants 1..n, puis arme de la caisse (« - » sans caisse).
func TestEncounterVectors(t *testing.T) {
	cfg := loadConfig(t)
	vectors := []struct {
		seed                           uint64
		area                           float32
		threat, level, groups, players int
		robots, crate                  string
	}{
		{1, 12, 1, 1, 0, 1, "SOLDIER SCOUT", "-"},
		{2, 12, 2, 1, 0, 1, "SOLDIER SCOUT", "-"},
		{3, 50, 1, 1, 0, 1, "SOLDIER SCOUT SOLDIER SCOUT", "-"},
		{4, 50, 2, 3, 2, 1, "SCOUT SOLDIER SOLDIER SCOUT SOLDIER SCOUT", "-"},
		{5, 50, 3, 1, 0, 2, "SCOUT SCOUT SCOUT MARKSMAN SCOUT MARKSMAN", "-"},
		{6, 150, 1, 4, 0, 1, "SOLDIER BRUTE SOLDIER SOLDIER SCOUT SCOUT", "-"},
		{7, 150, 5, 20, 10, 4, "SOLDIER SCOUT BRUTE SCOUT MARKSMAN SOLDIER SCOUT SOLDIER BRUTE SCOUT MARKSMAN SOLDIER", "-"},
		{math.MaxInt64, 150, 2, 2, 3, 3, "SCOUT SOLDIER BRUTE SCOUT SOLDIER SOLDIER SOLDIER SCOUT SOLDIER BRUTE BRUTE SCOUT", "-"},
		// Avec caisse d'arme : le premier robot est le Soldat de garde.
		{1234567890, 34.5, 3, 5, 1, 1, "SOLDIER SOLDIER MARKSMAN SCOUT SCOUT", "SNIPER_RIFLE"},
		{0, 50, 2, 2, 0, 1, "SOLDIER SCOUT SOLDIER SCOUT SCOUT", "ASSAULT_RIFLE"},
		{22, 50, 2, 2, 0, 1, "SOLDIER SOLDIER SOLDIER SCOUT", "SNIPER_RIFLE"},
	}
	for _, v := range vectors {
		encounter, err := Generate(cfg, v.seed, v.area, v.threat, v.level, v.groups, v.players, []string{"PISTOL"})
		if err != nil {
			t.Fatalf("graine %d : %v", v.seed, err)
		}
		crate := "-"
		if len(encounter.Pickups) > 0 {
			crate = encounter.Pickups[0].Weapon
			if len(encounter.Pickups) != 1 || encounter.Pickups[0] != (Pickup{PickupID: 1, Type: "WEAPON_CRATE", Weapon: crate}) {
				t.Errorf("graine %d : objets %+v", v.seed, encounter.Pickups)
			}
		}
		if got := types(encounter.Robots); got != v.robots || crate != v.crate {
			t.Errorf("graine %d : %q, caisse %s ; attendu %q, caisse %s", v.seed, got, crate, v.robots, v.crate)
		}
		for i, robot := range encounter.Robots {
			if robot.RobotID != i+1 {
				t.Errorf("graine %d : robot n° %d a l'identifiant %d", v.seed, i+1, robot.RobotID)
			}
		}
	}
	if _, err := Generate(cfg, 1, 12, 0, 1, 0, 1, nil); err == nil {
		t.Error("menace 0 acceptée")
	}
}

// Règles de l'annexe A sur mille graines : budget et plafond tenus, au moins un robot
// garanti, types interdits absents, garde en tête quand il y a une caisse.
func TestGenerateRespectsTheRules(t *testing.T) {
	cfg := loadConfig(t)
	crates := 0
	for seed := range uint64(1000) {
		level, threat := int(seed%6)+1, int(seed%5)+1
		area := []float32{12, 50, 150}[seed%3]
		encounter, err := Generate(cfg, seed, area, threat, level, int(seed%4), 1, []string{"PISTOL"})
		if err != nil {
			t.Fatal(err)
		}
		tier := TierFor(cfg.Spawn.AreaTiers, area)
		budget, _ := Budget(cfg.Spawn.BudgetFactors, tier.BaseBudget, threat, level, int(seed%4), 1)
		cost, guaranteed := 0, false
		for _, robot := range encounter.Robots {
			settings := cfg.Robots.Robots[robot.Type]
			cost += settings.SpawnCost
			guaranteed = guaranteed || slices.Contains(cfg.Spawn.GuaranteedTypes, robot.Type)
			if !IsAllowed(settings, level, threat) {
				t.Fatalf("graine %d : %s interdit au niveau %d, menace %d", seed, robot.Type, level, threat)
			}
		}
		if cost > budget || len(encounter.Robots) > tier.MaxRobots || len(encounter.Robots) == 0 || !guaranteed {
			t.Fatalf("graine %d : %q coûte %d pour un budget de %d (plafond %d)", seed, types(encounter.Robots), cost, budget, tier.MaxRobots)
		}
		if len(encounter.Pickups) > 0 {
			crates++
			if level < 2 || encounter.Robots[0].Type != "SOLDIER" || encounter.Pickups[0].Weapon == "PISTOL" {
				t.Fatalf("graine %d, niveau %d : caisse %+v gardée par %s", seed, level, encounter.Pickups[0], encounter.Robots[0].Type)
			}
		}
	}
	if crates < 40 || crates > 140 { // 10 % des groupes à partir du niveau 2, soit 5 graines sur 6
		t.Errorf("%d caisses sur 1000 groupes", crates)
	}
}

func TestWeaponCrateAndGuardEdgeCases(t *testing.T) {
	cfg := loadConfig(t)
	// Toutes les armes prêtables déjà débloquées : pas de caisse, un seul tirage consommé.
	all := balance.WeaponIDs
	for seed := range uint64(200) {
		random, reference := pcg.New(seed), pcg.New(seed)
		reference.Float32()
		if crate := RollWeaponCrate(cfg, 30, all, random); crate != "" || random.Uint32() != reference.Uint32() {
			t.Fatalf("graine %d : caisse %q avec tout débloqué, ou tirage en trop", seed, crate)
		}
	}
	// Garde impossible : budget inférieur au coût du Soldat. Le groupe est composé sans garde.
	tier := cfg.Spawn.AreaTiers[0]
	robots, guarded := Compose(cfg, tier, 1, 1, 1, true, pcg.New(1))
	if guarded || types(robots) != "SCOUT" {
		t.Errorf("budget 1 avec garde demandée : %q, gardé = %v", types(robots), guarded)
	}
	// Aucun budget : aucun robot, aucun tirage.
	if robots, guarded := Compose(cfg, tier, 0, 1, 1, false, pcg.New(1)); len(robots) != 0 || !guarded {
		t.Errorf("budget nul : %q, gardé = %v", types(robots), guarded)
	}
	// Dérogation de menace : le Tireur d'élite est autorisé au niveau 1 à partir de la menace 3.
	marksman := cfg.Robots.Robots["MARKSMAN"]
	if IsAllowed(marksman, 1, 2) || !IsAllowed(marksman, 1, 3) || !IsAllowed(marksman, 4, 1) || IsAllowed(cfg.Robots.Robots["BRUTE"], 1, 5) {
		t.Error("niveau minimal ou dérogation de menace mal appliqués")
	}
}
