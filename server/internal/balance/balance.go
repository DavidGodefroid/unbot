// Package balance charge les fichiers de réglage de balance/ (docs/spec.md, annexe D),
// les mêmes que ceux lus par core/. Aucune valeur d'équilibrage n'est écrite en dur dans
// le serveur.
package balance

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
)

const (
	// DirEnv nomme la variable d'environnement qui donne le dossier des fichiers de réglage.
	DirEnv = "UNBOT_BALANCE_DIR"
	// DefaultDir est le dossier lu quand DirEnv est absente : balance/ y est monté dans
	// le conteneur Nakama.
	DefaultDir = "/nakama/data/balance"
)

// Bornes de la colonne cell_state.threat_level (server/migrations/0001_init.sql).
const (
	sqlMinThreat = 1
	sqlMaxThreat = 5
)

// Files liste les sept fichiers de réglage. Tous doivent être présents et bien formés,
// même ceux dont le serveur ne lit encore aucune valeur.
var Files = []string{
	"player.json", "weapons.json", "robots.json", "spawn.json",
	"pickups.json", "progression.json", "safety.json",
}

// Config regroupe les réglages dont le serveur a besoin.
type Config struct {
	Weapons     Weapons
	Spawn       Spawn
	Progression Progression
	Robots      Robots
	Pickups     Pickups
	Player      Player
	// Raw garde le texte de chaque fichier, par nom, pour les lots qui liront d'autres clés.
	Raw map[string]json.RawMessage
}

// Weapons reprend weapons.json.
type Weapons struct {
	WeakPointMultiplier Decimal           `json:"weak_point_multiplier"`
	SwitchTimeS         Decimal           `json:"switch_time_s"`
	Weapons             map[string]Weapon `json:"weapons"`
	// Falloff et MaxShotDistanceM servent au serveur de match (squad.go).
	Falloff          Falloff `json:"falloff"`
	MaxShotDistanceM float64 `json:"max_shot_distance_m"`
}

// Weapon est une arme du joueur.
type Weapon struct {
	UnlockLevel  int     `json:"unlock_level"`
	Damage       int     `json:"damage"`
	FireRatePerS Decimal `json:"fire_rate_per_s"`
	Magazine     int     `json:"magazine"`
	// Clés lues par le serveur de match (squad.go).
	EffectiveRangeM float64 `json:"effective_range_m"`
	ReloadS         float64 `json:"reload_s"`
	ReserveMax      *int    `json:"reserve_max"` // nil : réserve illimitée
	AmmoCrateRefill int     `json:"ammo_crate_refill"`
}

// Spawn reprend les clés de spawn.json utiles au serveur.
type Spawn struct {
	AreaTiers       []AreaTier    `json:"area_tiers"`
	BudgetFactors   BudgetFactors `json:"budget_factors"`
	GuaranteedTypes []string      `json:"guaranteed_types"`
	Threat          Threat        `json:"threat"`
	Cell            Cell          `json:"cell"`
	// NextGroupDelayS est lu par le serveur de match (squad.go).
	NextGroupDelayS Range `json:"next_group_delay_s"`
}

// Threat règle le niveau de menace par cellule (docs/spec.md, section 6).
type Threat struct {
	Min                    int `json:"min"`
	Max                    int `json:"max"`
	PeriodMinutes          int `json:"period_minutes"`
	KillsBonusThreshold    int `json:"kills_bonus_threshold"`
	DefaultWithoutLocation int `json:"default_without_location"`
}

// Cell règle le découpage du monde en cellules H3.
type Cell struct {
	H3Resolution int `json:"h3_resolution"`
}

// Progression reprend progression.json.
type Progression struct {
	XPPerPoint       float64      `json:"xp_per_point"`
	XPPerLevelFactor int          `json:"xp_per_level_factor"`
	MaxLevel         int          `json:"max_level"`
	Leaderboards     Leaderboards `json:"leaderboards"`
	Plausibility     Plausibility `json:"plausibility"`
}

// Leaderboards règle les classements.
type Leaderboards struct {
	WeeklyResetCronUTC string `json:"weekly_reset_cron_utc"`
}

// Plausibility règle les contrôles de vraisemblance et les durées de rétention.
type Plausibility struct {
	EncounterTTLMinutes     int `json:"encounter_ttl_minutes"`
	MaxRequestsPerHour      int `json:"max_requests_per_hour"`
	FailuresBeforeExclusion int `json:"failures_before_exclusion"`
	FailureWindowHours      int `json:"failure_window_hours"`
	CellRetentionHours      int `json:"cell_retention_hours"`
	// CellStateRetentionMinutes est la durée de garde des lignes de cell_state (ADR 0013).
	// cell_state_retention_days, gardé au contrat, n'est plus lu.
	CellStateRetentionMinutes int `json:"cell_state_retention_minutes"`
}

// Dir rend le dossier des réglages : la valeur de DirEnv donnée par getenv, sinon DefaultDir.
func Dir(getenv func(string) string) string {
	if dir := getenv(DirEnv); dir != "" {
		return dir
	}
	return DefaultDir
}

// Load lit et valide les sept fichiers du dossier dir. L'erreur nomme le fichier en cause.
// Les clés que le serveur ne lit pas sont tolérées : le contrat de balance/ autorise les
// ajouts (ADR 0002), et la conformité aux schémas est vérifiée par tools/check.sh balance.
func Load(dir string) (*Config, error) {
	cfg := &Config{Raw: make(map[string]json.RawMessage, len(Files))}
	for _, name := range Files {
		data, err := os.ReadFile(filepath.Join(dir, name)) //nolint:gosec // dossier choisi par l'exploitant
		if err != nil {
			return nil, fmt.Errorf("balance: %s illisible dans %s (variable %s) : %w", name, dir, DirEnv, err)
		}
		if !json.Valid(data) || !bytes.HasPrefix(bytes.TrimSpace(data), []byte("{")) {
			return nil, fmt.Errorf("balance: %s n'est pas un objet JSON valide", name)
		}
		cfg.Raw[name] = data
	}
	targets := map[string]any{
		"weapons.json": &cfg.Weapons, "spawn.json": &cfg.Spawn, "progression.json": &cfg.Progression,
		"robots.json": &cfg.Robots, "pickups.json": &cfg.Pickups, "player.json": &cfg.Player,
	}
	for name, target := range targets {
		if err := json.Unmarshal(cfg.Raw[name], target); err != nil {
			return nil, fmt.Errorf("balance: %s : %w", name, err)
		}
	}
	if err := cfg.validate(); err != nil {
		return nil, fmt.Errorf("balance: %w", err)
	}
	return cfg, nil
}

// validate refuse les valeurs absentes (zéro) ou incohérentes dont dépend le serveur.
func (c *Config) validate() error {
	t, p := c.Spawn.Threat, c.Progression
	checks := []struct {
		ok  bool
		msg string
	}{
		{len(c.Weapons.Weapons) > 0, "weapons.json : weapons est vide"},
		{t.Min >= sqlMinThreat && t.Max >= t.Min && t.Max <= sqlMaxThreat,
			"spawn.json : threat.min et threat.max doivent vérifier 1 <= min <= max <= 5 " +
				"(contrainte CHECK de cell_state.threat_level ; l'élargir demande une migration)"},
		{t.PeriodMinutes >= 1 && t.PeriodMinutes <= 60 && 60%max(t.PeriodMinutes, 1) == 0,
			"spawn.json : threat.period_minutes doit diviser 60 (périodes alignées sur l'heure UTC)"},
		{t.KillsBonusThreshold >= 1, "spawn.json : threat.kills_bonus_threshold doit être >= 1"},
		{t.DefaultWithoutLocation >= t.Min && t.DefaultWithoutLocation <= t.Max,
			"spawn.json : threat.default_without_location doit être entre min et max"},
		{c.Spawn.Cell.H3Resolution >= 1 && c.Spawn.Cell.H3Resolution <= 15,
			"spawn.json : cell.h3_resolution doit être entre 1 et 15"},
		{p.XPPerLevelFactor >= 1, "progression.json : xp_per_level_factor doit être >= 1"},
		{p.MaxLevel >= 1, "progression.json : max_level doit être >= 1"},
		{p.Plausibility.CellStateRetentionMinutes >= 2*max(t.PeriodMinutes, 1),
			"progression.json : plausibility.cell_state_retention_minutes doit couvrir au moins deux périodes " +
				"de threat.period_minutes : la menace relit la période précédente"},
	}
	var errs []error
	for _, check := range checks {
		if !check.ok {
			errs = append(errs, errors.New(check.msg))
		}
	}
	for name, weapon := range c.Weapons.Weapons {
		if weapon.UnlockLevel < 1 {
			errs = append(errs, fmt.Errorf("weapons.json : weapons.%s.unlock_level doit être >= 1", name))
		}
	}
	errs = append(errs, c.validateGame()...)
	return errors.Join(append(errs, c.validateSquad()...)...)
}
