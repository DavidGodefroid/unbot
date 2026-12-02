package balance

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// repoDir est le dossier balance/ du dépôt, vu depuis server/internal/balance.
const repoDir = "../../../balance"

func TestLoadRepoFiles(t *testing.T) {
	cfg, err := Load(repoDir)
	if err != nil {
		t.Fatalf("Load(%s) : %v", repoDir, err)
	}
	// Valeurs de docs/spec.md, section 6 et annexe A.
	if got := cfg.Progression; got.XPPerLevelFactor != 300 || got.MaxLevel != 30 || got.XPPerPoint != 1 {
		t.Errorf("progression = %+v, attendu facteur 300, niveau maximal 30, 1 XP par point", got)
	}
	if got := cfg.Progression.Plausibility; got.CellStateRetentionMinutes != 60 || got.MaxRequestsPerHour != 30 {
		t.Errorf("plausibility = %+v, attendu rétention de cell_state de 60 minutes (ADR 0013) et 30 demandes par heure", got)
	}
	want := Threat{Min: 1, Max: 5, PeriodMinutes: 30, KillsBonusThreshold: 50, DefaultWithoutLocation: 2}
	if cfg.Spawn.Threat != want {
		t.Errorf("threat = %+v, attendu %+v", cfg.Spawn.Threat, want)
	}
	if cfg.Spawn.Cell.H3Resolution != 9 {
		t.Errorf("h3_resolution = %d, attendu 9", cfg.Spawn.Cell.H3Resolution)
	}
	levels := map[string]int{"PISTOL": 1, "ASSAULT_RIFLE": 3, "SNIPER_RIFLE": 8}
	for name, level := range levels {
		if got := cfg.Weapons.Weapons[name].UnlockLevel; got != level {
			t.Errorf("unlock_level de %s = %d, attendu %d", name, got, level)
		}
	}
	if len(cfg.Weapons.Weapons) != len(levels) || len(cfg.Raw) != len(Files) || len(Files) != 7 {
		t.Errorf("%d armes et %d fichiers chargés, attendu 3 et 7", len(cfg.Weapons.Weapons), len(cfg.Raw))
	}
}

// Le contrat de balance/ autorise l'ajout de clés (ADR 0002) : elles ne gênent pas le serveur.
func TestLoadToleratesUnknownKeys(t *testing.T) {
	for _, file := range []string{"spawn.json", "progression.json", "weapons.json", "player.json"} {
		dir := copyRepo(t, file, func(s string) string {
			return strings.Replace(s, "{", `{"cle_future": {"a": [1, 2]},`, 1)
		})
		if _, err := Load(dir); err != nil {
			t.Errorf("clé inconnue dans %s : %v", file, err)
		}
	}
	cfg, err := Load(repoDir)
	if err != nil || !strings.Contains(string(cfg.Raw["weapons.json"]), "max_shot_distance_m") {
		t.Errorf("clé de l'ADR 0002 absente du texte gardé (%v)", err)
	}
}

func TestDir(t *testing.T) {
	env := map[string]string{}
	getenv := func(key string) string { return env[key] }
	if got := Dir(getenv); got != DefaultDir {
		t.Errorf("Dir sans variable = %q, attendu %q", got, DefaultDir)
	}
	env[DirEnv] = "/ailleurs"
	if got := Dir(getenv); got != "/ailleurs" {
		t.Errorf("Dir avec variable = %q", got)
	}
}

// copyRepo copie balance/ dans un dossier temporaire en appliquant edit au fichier name
// (edit nil : le fichier est omis).
func copyRepo(t *testing.T, name string, edit func(string) string) string {
	t.Helper()
	dir := t.TempDir()
	for _, file := range Files {
		data, err := os.ReadFile(filepath.Join(repoDir, file))
		if err != nil {
			t.Fatal(err)
		}
		if file == name {
			if edit == nil {
				continue
			}
			data = []byte(edit(string(data)))
		}
		if err := os.WriteFile(filepath.Join(dir, file), data, 0o600); err != nil {
			t.Fatal(err)
		}
	}
	return dir
}

func TestLoadErrors(t *testing.T) {
	replace := func(old, repl string) func(string) string {
		return func(s string) string {
			if !strings.Contains(s, old) {
				t.Fatalf("%q absent du fichier de réglage : test à mettre à jour", old)
			}
			return strings.Replace(s, old, repl, 1)
		}
	}
	cases := []struct {
		label, file string
		edit        func(string) string
		want        string
	}{
		{"fichier absent", "safety.json", nil, "safety.json illisible"},
		{"JSON tronqué", "robots.json", func(s string) string { return s[:len(s)/2] }, "robots.json n'est pas un objet JSON"},
		{"tableau au lieu d'objet", "player.json", func(string) string { return "[]" }, "player.json n'est pas un objet JSON"},
		{"mauvais type", "progression.json", replace(`"max_level": 30`, `"max_level": "30"`), "progression.json"},
		{"clé absente", "progression.json", replace(`"max_level"`, `"max_levels"`), "max_level doit être >= 1"},
		{"facteur nul", "progression.json", replace(`"xp_per_level_factor": 300`, `"xp_per_level_factor": 0`), "xp_per_level_factor"},
		{"rétention absente", "progression.json", replace(`"cell_state_retention_minutes": 60`, `"x": 60`), "cell_state_retention_minutes"},
		{"rétention plus courte que deux périodes", "progression.json", replace(`"cell_state_retention_minutes": 60`, `"cell_state_retention_minutes": 59`), "deux périodes"},
		{"menace inversée", "spawn.json", replace(`"max": 5`, `"max": 0`), "1 <= min <= max"},
		{"menace au-delà de la contrainte SQL", "spawn.json", replace(`"max": 5`, `"max": 6`), "contrainte CHECK de cell_state.threat_level"},
		{"menace minimale nulle", "spawn.json", replace(`"min": 1`, `"min": 0`), "1 <= min <= max <= 5"},
		{"période non alignée", "spawn.json", replace(`"period_minutes": 30`, `"period_minutes": 45`), "doit diviser 60"},
		{"période nulle", "spawn.json", replace(`"period_minutes": 30`, `"period_minutes": 0`), "doit diviser 60"},
		{"seuil nul", "spawn.json", replace(`"kills_bonus_threshold": 50`, `"kills_bonus_threshold": 0`), "kills_bonus_threshold"},
		{"défaut hors bornes", "spawn.json", replace(`"default_without_location": 2`, `"default_without_location": 6`), "default_without_location"},
		{"résolution hors bornes", "spawn.json", replace(`"h3_resolution": 9`, `"h3_resolution": 16`), "h3_resolution"},
		{"aucune arme", "weapons.json", func(string) string { return `{"weapons": {}}` }, "weapons est vide"},
		{"déblocage absent", "weapons.json", replace(`"unlock_level": 3`, `"unlock_level": 0`), "weapons.ASSAULT_RIFLE.unlock_level"},
	}
	for _, tc := range cases {
		t.Run(tc.label, func(t *testing.T) {
			_, err := Load(copyRepo(t, tc.file, tc.edit))
			if err == nil || !strings.Contains(err.Error(), tc.want) {
				t.Fatalf("erreur = %v, attendu un message contenant %q", err, tc.want)
			}
		})
	}
}
