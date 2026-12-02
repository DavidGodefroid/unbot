package balance

import (
	"strings"
	"testing"
)

// Valeurs de docs/spec.md, section 2 et annexe A, relues dans balance/.
func TestLoadGameSettings(t *testing.T) {
	cfg, err := Load(repoDir)
	if err != nil {
		t.Fatal(err)
	}
	tiers := cfg.Spawn.AreaTiers
	if len(tiers) != 3 || *tiers[0].MaxAreaM2 != 20 || *tiers[1].MaxAreaM2 != 100 || tiers[2].MaxAreaM2 != nil ||
		tiers[0].BaseBudget != 3 || tiers[1].MinRobots != 4 || tiers[2].MaxRobots != 12 {
		t.Errorf("paliers = %+v", tiers)
	}
	f := cfg.Spawn.BudgetFactors
	if f.PerThreatLevel.String() != "0.15" || f.PerPlayerLevel.String() != "0.05" || f.PerGroupInStreak.String() != "0.1" ||
		f.PerExtraPlayer.String() != "0.6" || f.PlayerLevelCap != 20 || f.GroupsInStreakCap != 10 {
		t.Errorf("coefficients du budget = %+v", f)
	}
	if got := f.PerThreatLevel.MustRat().String(); got != "3/20" {
		t.Errorf("0,15 exact = %s, attendu 3/20", got)
	}
	if got := (Decimal{}).MustRat().Sign(); got != 0 {
		t.Errorf("décimal absent = %d, attendu zéro", got)
	}
	marksman := cfg.Robots.Robots["MARKSMAN"]
	if marksman.Health != 80 || marksman.Points != 100 || marksman.SpawnCost != 4 || marksman.MinPlayerLevel != 4 ||
		marksman.MinThreatOverride == nil || *marksman.MinThreatOverride != 3 || cfg.Robots.Robots["SCOUT"].MinThreatOverride != nil {
		t.Errorf("tireur d'élite = %+v", marksman)
	}
	crate := cfg.Pickups.WeaponCrate
	if crate.ChancePerGroup != 0.1 || crate.MinPlayerLevel != 2 || crate.MinGuards != 1 || crate.GuardType != "SOLDIER" || len(crate.LoanAmmo) != 2 {
		t.Errorf("caisse d'arme = %+v", crate)
	}
	rifle := cfg.Weapons.Weapons["SNIPER_RIFLE"]
	if rifle.Damage != 120 || rifle.Magazine != 5 || cfg.Weapons.Weapons["PISTOL"].Magazine != 12 || rifle.FireRatePerS.MustRat().String() != "7/10" || cfg.Weapons.WeakPointMultiplier.MustRat().String() != "2/1" {
		t.Errorf("fusil de précision = %+v, point faible ×%s", rifle, cfg.Weapons.WeakPointMultiplier)
	}
	if cfg.Player.Streak != (Streak{BonusPerKill: 0.1, MaxMultiplier: 3}) || cfg.Progression.Leaderboards.WeeklyResetCronUTC != "0 0 * * 1" {
		t.Errorf("série = %+v, cron = %q", cfg.Player.Streak, cfg.Progression.Leaderboards.WeeklyResetCronUTC)
	}
}

func TestLoadGameErrors(t *testing.T) {
	cases := []struct{ label, file, old, repl, want string }{
		{"aucun palier", "spawn.json", `"area_tiers": [`, `"area_tiers": [], "x": [`, "area_tiers est vide"},
		{"palier sans budget", "spawn.json", `"base_budget": 3`, `"base_budget": 0`, "area_tiers[0]"},
		{"coefficient négatif", "spawn.json", `"per_threat_level": 0.15`, `"per_threat_level": -0.15`, "quatre coefficients"},
		{"coefficient en chaîne", "spawn.json", `"per_player_level": 0.05`, `"per_player_level": "0.05"`, "spawn.json"},
		{"plafond négatif", "spawn.json", `"player_level_cap": 20`, `"player_level_cap": -1`, "plafond négatif"},
		{"type garanti inconnu", "spawn.json", `"SCOUT",`, `"DRONE",`, `"DRONE"`},
		{"aucun type garanti", "spawn.json", `"guaranteed_types": [`, `"guaranteed_types": [], "y": [`, "guaranteed_types est vide"},
		{"robot sans vie", "robots.json", `"health": 250`, `"health": 0`, "robots.BRUTE"},
		{"robot absent", "robots.json", `"MARKSMAN": {`, `"SNIPER": {`, "robots.MARKSMAN"},
		{"garde inconnu", "pickups.json", `"guard_type": "SOLDIER"`, `"guard_type": "TANK"`, `"TANK"`},
		{"arme prêtée inconnue", "pickups.json", `"SNIPER_RIFLE": 10`, `"BAZOOKA": 10`, `"BAZOOKA"`},
		{"chance hors bornes", "pickups.json", `"chance_per_group": 0.1`, `"chance_per_group": 1.5`, "chance_per_group"},
		{"point faible absent", "weapons.json", `"weak_point_multiplier": 2.0`, `"z": 2.0`, "weak_point_multiplier"},
		{"arme sans cadence", "weapons.json", `"fire_rate_per_s": 9.0`, `"fire_rate_per_s": 0`, "weapons.ASSAULT_RIFLE"},
		{"multiplicateur de série", "player.json", `"max_multiplier": 3.0`, `"max_multiplier": 0.5`, "max_multiplier"},
		{"expérience négative", "progression.json", `"xp_per_point": 1.0`, `"xp_per_point": -1`, "xp_per_point"},
		{"cron absent", "progression.json", `"weekly_reset_cron_utc": "0 0 * * 1"`, `"weekly_reset_cron_utc": ""`, "weekly_reset_cron_utc"},
		{"limite de demandes nulle", "progression.json", `"max_requests_per_hour": 30`, `"max_requests_per_hour": 0`, "max_requests_per_hour"},
		{"arme sans chargeur", "weapons.json", `"magazine": 30`, `"magazine": 0`, "weapons.ASSAULT_RIFLE"},
		// Une rencontre encore complétable garde sa cellule : échéance avant la rétention.
		{"échéance égale à la rétention", "progression.json", `"encounter_ttl_minutes": 60`, `"encounter_ttl_minutes": 1440`, "inférieur à cell_retention_hours"},
		{"rétention plus courte que l'échéance", "progression.json", `"cell_retention_hours": 24`, `"cell_retention_hours": 1`, "inférieur à cell_retention_hours"},
		{"autre jour de remise à zéro", "progression.json", `"weekly_reset_cron_utc": "0 0 * * 1"`, `"weekly_reset_cron_utc": "0 0 * * 2"`, "lundi 00:00 UTC"},
	}
	for _, tc := range cases {
		t.Run(tc.label, func(t *testing.T) {
			dir := copyRepo(t, tc.file, func(s string) string {
				if !strings.Contains(s, tc.old) {
					t.Fatalf("%q absent de %s : test à mettre à jour", tc.old, tc.file)
				}
				return strings.Replace(s, tc.old, tc.repl, 1)
			})
			if _, err := Load(dir); err == nil || !strings.Contains(err.Error(), tc.want) {
				t.Fatalf("erreur = %v, attendu un message contenant %q", err, tc.want)
			}
		})
	}
}
