package balance

import (
	"encoding/json"
	"fmt"
	"math/big"
	"slices"
)

// Ordre des énumérations de proto/match.proto, celui de RobotType et de WeaponId dans
// Game.Core. La composition d'un groupe en dépend : les candidats d'un tirage sont
// parcourus dans cet ordre, côté client comme côté serveur.
var (
	RobotTypes = []string{"SCOUT", "SOLDIER", "BRUTE", "MARKSMAN"}
	WeaponIDs  = []string{"PISTOL", "ASSAULT_RIFLE", "SNIPER_RIFLE"}
)

// WeeklyResetMonday est la seule remise à zéro hebdomadaire que le serveur sait tenir :
// lundi à 00:00 UTC (annexe A), en expression cron.
const WeeklyResetMonday = "0 0 * * 1"

// Decimal est un nombre décimal de balance/ gardé tel qu'il est écrit (« 0.15 »), pour
// les calculs exacts : jamais de flottant binaire dans le budget ni dans la vraisemblance.
type Decimal struct{ text string }

// UnmarshalJSON n'accepte qu'un nombre JSON : pas de chaîne, que json.Number tolérerait.
func (d *Decimal) UnmarshalJSON(data []byte) error {
	if len(data) > 0 && data[0] == '"' {
		return fmt.Errorf("nombre décimal attendu, reçu la chaîne %s", data)
	}
	var number json.Number
	err := json.Unmarshal(data, &number)
	d.text = number.String()
	return err
}

// String rend le décimal tel qu'il est écrit dans le fichier.
func (d Decimal) String() string { return d.text }

// Rat rend la valeur exacte du décimal ; ok est faux s'il est absent ou mal formé.
func (d Decimal) Rat() (value *big.Rat, ok bool) {
	return new(big.Rat).SetString(d.text)
}

// MustRat rend la valeur exacte d'un décimal déjà validé par Load, zéro sinon.
func (d Decimal) MustRat() *big.Rat {
	if value, ok := d.Rat(); ok {
		return value
	}
	return new(big.Rat)
}

// AreaTier est un palier de surface jouable (annexe A, « Budget d'apparition »).
type AreaTier struct {
	MaxAreaM2  *float64 `json:"max_area_m2"` // nil : sans limite
	BaseBudget int      `json:"base_budget"`
	MinRobots  int      `json:"min_robots"`
	MaxRobots  int      `json:"max_robots"`
}

// BudgetFactors porte les coefficients du budget d'apparition.
type BudgetFactors struct {
	PerThreatLevel    Decimal `json:"per_threat_level"`
	PerPlayerLevel    Decimal `json:"per_player_level"`
	PlayerLevelCap    int     `json:"player_level_cap"`
	PerGroupInStreak  Decimal `json:"per_group_in_streak"`
	GroupsInStreakCap int     `json:"groups_in_streak_cap"`
	PerExtraPlayer    Decimal `json:"per_extra_player"`
}

// Robots reprend les clés de robots.json utiles au serveur.
type Robots struct {
	Robots         map[string]Robot `json:"robots"`
	Arrival        Arrival          `json:"arrival"`
	BurstIntervalS float64          `json:"burst_interval_s"` // entre deux balles d'une rafale
}

// Body est le volume d'un robot (cylindre posé sur sa position).
type Body struct {
	RadiusM float64 `json:"radius_m"`
	HeightM float64 `json:"height_m"`
}

// Robot est un type de robot.
type Robot struct {
	Health            int  `json:"health"`
	Points            int  `json:"points"`
	SpawnCost         int  `json:"spawn_cost"`
	MinPlayerLevel    int  `json:"min_player_level"`
	MinThreatOverride *int `json:"min_threat_override"`
	// Clés lues par le serveur de match (squad.go).
	DamagePerShot int      `json:"damage_per_shot"`
	WeaponRangeM  *float64 `json:"weapon_range_m"` // nil : pas de portée maximale
	Body          Body     `json:"body"`
	AimTimeS      float64  `json:"aim_time_s"`
	ShotsPerBurst int      `json:"shots_per_burst"`
	ShotCooldownS float64  `json:"shot_cooldown_s"`
}

// Pickups reprend les clés de pickups.json utiles au serveur.
type Pickups struct {
	WeaponCrate WeaponCrate `json:"weapon_crate"`
	// Clés lues par le serveur de match (squad.go).
	PickupRadiusM float64   `json:"pickup_radius_m"`
	DespawnS      float64   `json:"despawn_s"`
	Medkit        Medkit    `json:"medkit"`
	AmmoCrate     AmmoCrate `json:"ammo_crate"`
}

// WeaponCrate règle la caisse d'arme (annexe A, « Objets »).
type WeaponCrate struct {
	ChancePerGroup float64        `json:"chance_per_group"`
	MinPlayerLevel int            `json:"min_player_level"`
	MinGuards      int            `json:"min_guards"`
	GuardType      string         `json:"guard_type"`
	LoanAmmo       map[string]int `json:"loan_ammo"`
}

// Player reprend les clés de player.json utiles au serveur.
type Player struct {
	Streak Streak `json:"streak"`
	// Clés lues par le serveur de match (squad.go).
	MaxHealth       int     `json:"max_health"`
	Regen           Regen   `json:"regen"`
	SoloRecoveryS   float64 `json:"solo_recovery_s"`
	DownedDurationS float64 `json:"downed_duration_s"`
	Revive          Revive  `json:"revive"`
	AssistBonus     float64 `json:"assist_bonus"`
	Squad           Squad   `json:"squad"`
}

// Streak règle le multiplicateur de série (section 2, « Robots »).
type Streak struct {
	BonusPerKill  float64 `json:"bonus_per_kill"`
	MaxMultiplier float64 `json:"max_multiplier"`
}

// validateGame refuse les valeurs absentes ou incohérentes dont dépendent la composition
// des groupes, le score et les contrôles de vraisemblance.
func (c *Config) validateGame() []error {
	var errs []error
	check := func(ok bool, format string, args ...any) {
		if !ok {
			errs = append(errs, fmt.Errorf(format, args...))
		}
	}
	notNegative := func(d Decimal) bool {
		value, ok := d.Rat()
		return ok && value.Sign() >= 0
	}
	check(len(c.Spawn.AreaTiers) > 0, "spawn.json : area_tiers est vide")
	for i, tier := range c.Spawn.AreaTiers {
		check(tier.BaseBudget >= 1 && tier.MinRobots >= 1 && tier.MaxRobots >= tier.MinRobots,
			"spawn.json : area_tiers[%d] doit vérifier base_budget >= 1 et 1 <= min_robots <= max_robots", i)
	}
	f := c.Spawn.BudgetFactors
	check(notNegative(f.PerThreatLevel) && notNegative(f.PerPlayerLevel) && notNegative(f.PerGroupInStreak) && notNegative(f.PerExtraPlayer),
		"spawn.json : budget_factors doit porter quatre coefficients décimaux positifs ou nuls")
	check(f.PlayerLevelCap >= 0 && f.GroupsInStreakCap >= 0, "spawn.json : budget_factors : plafond négatif")
	for _, name := range RobotTypes {
		robot, found := c.Robots.Robots[name]
		check(found && robot.Health >= 1 && robot.Points >= 0 && robot.SpawnCost >= 1 && robot.MinPlayerLevel >= 1,
			"robots.json : robots.%s doit porter health >= 1, points >= 0, spawn_cost >= 1 et min_player_level >= 1", name)
	}
	check(len(c.Spawn.GuaranteedTypes) > 0, "spawn.json : guaranteed_types est vide")
	crate := c.Pickups.WeaponCrate
	for _, name := range append(slices.Clone(c.Spawn.GuaranteedTypes), crate.GuardType) {
		check(slices.Contains(RobotTypes, name), "type de robot inconnu dans guaranteed_types ou guard_type : %q", name)
	}
	for name := range crate.LoanAmmo {
		check(slices.Contains(WeaponIDs, name), "pickups.json : weapon_crate.loan_ammo : arme inconnue %q", name)
	}
	check(crate.ChancePerGroup >= 0 && crate.ChancePerGroup <= 1 && crate.MinGuards >= 0,
		"pickups.json : weapon_crate doit vérifier 0 <= chance_per_group <= 1 et min_guards >= 0")
	multiplier, ok := c.Weapons.WeakPointMultiplier.Rat()
	check(ok && multiplier.Cmp(big.NewRat(1, 1)) >= 0, "weapons.json : weak_point_multiplier doit être >= 1")
	check(notNegative(c.Weapons.SwitchTimeS), "weapons.json : switch_time_s doit être un décimal positif ou nul")
	for _, name := range WeaponIDs {
		weapon, found := c.Weapons.Weapons[name]
		rate, ok := weapon.FireRatePerS.Rat()
		check(found && weapon.Damage >= 1 && ok && rate.Sign() > 0 && weapon.Magazine >= 1,
			"weapons.json : weapons.%s doit porter damage >= 1, fire_rate_per_s > 0 et magazine >= 1", name)
	}
	check(c.Player.Streak.BonusPerKill >= 0 && c.Player.Streak.MaxMultiplier >= 1,
		"player.json : streak doit vérifier bonus_per_kill >= 0 et max_multiplier >= 1")
	p := c.Progression
	check(p.XPPerPoint >= 0, "progression.json : xp_per_point doit être >= 0")
	check(p.Leaderboards.WeeklyResetCronUTC != "", "progression.json : leaderboards.weekly_reset_cron_utc est vide")
	pl := p.Plausibility
	check(pl.EncounterTTLMinutes >= 1 && pl.MaxRequestsPerHour >= 1 && pl.FailuresBeforeExclusion >= 1 &&
		pl.FailureWindowHours >= 1 && pl.CellRetentionHours >= 1,
		"progression.json : plausibility : encounter_ttl_minutes, max_requests_per_hour, failures_before_exclusion, "+
			"failure_window_hours et cell_retention_hours doivent être >= 1")
	// Une rencontre encore complétable a toujours sa cellule et sa composition : la
	// rétention ne les efface qu'après son échéance.
	check(pl.EncounterTTLMinutes < pl.CellRetentionHours*60,
		"progression.json : plausibility : encounter_ttl_minutes doit être inférieur à cell_retention_hours × 60")
	// Le classement de la semaine est une somme calculée en SQL depuis lundi 00:00 UTC :
	// la remise à zéro de Nakama doit tomber au même instant.
	check(p.Leaderboards.WeeklyResetCronUTC == WeeklyResetMonday,
		"progression.json : leaderboards.weekly_reset_cron_utc doit valoir %q (lundi 00:00 UTC) : "+
			"la somme hebdomadaire du serveur est calculée sur cette semaine", WeeklyResetMonday)
	return errs
}
