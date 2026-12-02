package balance

import (
	"strings"
	"testing"
)

// Valeurs de la section 2 et de l'annexe A lues par le serveur de match.
func TestLoadSquadSettings(t *testing.T) {
	cfg, err := Load(repoDir)
	if err != nil {
		t.Fatal(err)
	}
	p := cfg.Player
	if p.MaxHealth != 100 || p.Regen != (Regen{DelayS: 4, RatePerS: 5, Cap: 50}) || p.SoloRecoveryS != 60 || p.DownedDurationS != 45 {
		t.Errorf("joueur = %+v", p)
	}
	if p.Revive != (Revive{HoldS: 3, RadiusM: 2, Health: 50}) || p.AssistBonus != 0.3 || p.Squad != (Squad{MinPlayers: 2, MaxPlayers: 4}) {
		t.Errorf("relève, assistance ou escouade = %+v", p)
	}
	w := cfg.Weapons
	if w.Falloff != (Falloff{EndRangeFactor: 2, MinDamageFactor: 0.5}) || w.MaxShotDistanceM != 200 {
		t.Errorf("baisse des dégâts = %+v, distance maximale = %v", w.Falloff, w.MaxShotDistanceM)
	}
	rifle, pistol := w.Weapons["ASSAULT_RIFLE"], w.Weapons["PISTOL"]
	if rifle.EffectiveRangeM != 30 || rifle.ReloadS != 2 || *rifle.ReserveMax != 180 || rifle.AmmoCrateRefill != 60 || pistol.ReserveMax != nil {
		t.Errorf("fusil d'assaut = %+v, pistolet = %+v", rifle, pistol)
	}
	brute := cfg.Robots.Robots["BRUTE"]
	if brute.DamagePerShot != 30 || *brute.WeaponRangeM != 6 || cfg.Robots.Robots["SOLDIER"].WeaponRangeM != nil || cfg.Robots.Arrival.InvulnerableS != 0.5 {
		t.Errorf("brute = %+v, arrivée = %+v", brute, cfg.Robots.Arrival)
	}
	soldier := cfg.Robots.Robots["SOLDIER"]
	if soldier.Body != (Body{RadiusM: 0.35, HeightM: 1.7}) || soldier.AimTimeS != 1 || soldier.ShotsPerBurst != 3 || soldier.ShotCooldownS != 3 || cfg.Robots.BurstIntervalS != 0.15 {
		t.Errorf("soldat = %+v, rafale toutes les %v s", soldier, cfg.Robots.BurstIntervalS)
	}
	k := cfg.Pickups
	if k.PickupRadiusM != 1.5 || k.DespawnS != 120 || k.Medkit != (Medkit{HealthBelow: 60, MaxActive: 1, MinIntervalS: 45, HealFraction: 1}) ||
		k.AmmoCrate != (AmmoCrate{ReserveFractionBelow: 0.25, MaxActive: 1}) {
		t.Errorf("objets = %+v", k)
	}
	if cfg.Spawn.NextGroupDelayS != (Range{Min: 20, Max: 40}) {
		t.Errorf("délai entre deux groupes = %+v", cfg.Spawn.NextGroupDelayS)
	}
}

func TestLoadSquadErrors(t *testing.T) {
	cases := []struct{ file, old, repl, want string }{
		{"player.json", `"max_health": 100`, `"max_health": 0`, "max_health"},
		{"player.json", `"downed_duration_s": 45.0`, `"downed_duration_s": 0`, "downed_duration_s"},
		{"player.json", `"hold_s": 3.0`, `"hold_s": 0`, "revive"},
		{"player.json", `"assist_bonus": 0.3`, `"assist_bonus": -1`, "assist_bonus"},
		{"player.json", `"max_players": 4`, `"max_players": 1`, "squad.min_players"},
		{"weapons.json", `"max_shot_distance_m": 200.0`, `"max_shot_distance_m": 0`, "max_shot_distance_m"},
		{"weapons.json", `"effective_range_m": 30.0`, `"effective_range_m": 0`, "weapons.ASSAULT_RIFLE"},
		{"robots.json", `"weapon_range_m": 6.0`, `"weapon_range_m": 0`, "robots.BRUTE"},
		{"robots.json", `"invulnerable_s": 0.5`, `"invulnerable_s": -1`, "arrival.invulnerable_s"},
		{"robots.json", `"shots_per_burst": 3`, `"shots_per_burst": 0`, "robots.SOLDIER"},
		{"pickups.json", `"pickup_radius_m": 1.5`, `"pickup_radius_m": 0`, "pickup_radius_m"},
		{"spawn.json", `"max": 40.0`, `"max": 10.0`, "next_group_delay_s"},
	}
	for _, tc := range cases {
		dir := copyRepo(t, tc.file, func(s string) string {
			if !strings.Contains(s, tc.old) {
				t.Fatalf("%q absent de %s", tc.old, tc.file)
			}
			return strings.Replace(s, tc.old, tc.repl, 1)
		})
		if _, err := Load(dir); err == nil || !strings.Contains(err.Error(), tc.want) {
			t.Errorf("%s %s : erreur = %v, attendu %q", tc.file, tc.repl, err, tc.want)
		}
	}
}
