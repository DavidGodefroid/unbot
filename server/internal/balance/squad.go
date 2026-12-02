package balance

import "fmt"

// Réglages lus par le serveur de match d'escouade (docs/spec.md, section 5) : il tient la
// vie des joueurs et des robots, vérifie les tirs et distribue le butin, avec les mêmes
// valeurs que Game.Core.

// Range est un intervalle fermé de balance/.
type Range struct {
	Min float64 `json:"min"`
	Max float64 `json:"max"`
}

// Falloff règle la baisse des dégâts au-delà de la portée utile (annexe A).
type Falloff struct {
	EndRangeFactor  float64 `json:"end_range_factor"`
	MinDamageFactor float64 `json:"min_damage_factor"`
}

// Arrival règle l'arrivée d'un robot : il est invulnérable pendant InvulnerableS.
type Arrival struct {
	InvulnerableS float64 `json:"invulnerable_s"`
}

// Regen règle la régénération de la vie (section 2).
type Regen struct {
	DelayS   float64 `json:"delay_s"`
	RatePerS float64 `json:"rate_per_s"`
	Cap      int     `json:"cap"`
}

// Revive règle la relève d'un joueur à terre.
type Revive struct {
	HoldS   float64 `json:"hold_s"`
	RadiusM float64 `json:"radius_m"`
	Health  int     `json:"health"`
}

// Squad règle la taille d'une escouade.
type Squad struct {
	MinPlayers int `json:"min_players"`
	MaxPlayers int `json:"max_players"`
}

// Medkit règle la trousse de soin (annexe A, « Objets »).
type Medkit struct {
	HealthBelow  int     `json:"health_below"`
	MaxActive    int     `json:"max_active"`
	MinIntervalS float64 `json:"min_interval_s"`
	HealFraction float64 `json:"heal_fraction"`
}

// AmmoCrate règle la caisse de munitions.
type AmmoCrate struct {
	ReserveFractionBelow float64 `json:"reserve_fraction_below"`
	MaxActive            int     `json:"max_active"`
}

// validateSquad refuse les valeurs absentes ou incohérentes dont dépend le match.
func (c *Config) validateSquad() []error {
	var errs []error
	check := func(ok bool, format string, args ...any) {
		if !ok {
			errs = append(errs, fmt.Errorf(format, args...))
		}
	}
	p := c.Player
	check(p.MaxHealth >= 1 && p.Regen.Cap >= 0 && p.Regen.Cap <= p.MaxHealth && p.Regen.DelayS >= 0 && p.Regen.RatePerS >= 0,
		"player.json : max_health >= 1 et regen (delay_s, rate_per_s >= 0, cap entre 0 et max_health)")
	check(p.SoloRecoveryS >= 0 && p.DownedDurationS > 0, "player.json : solo_recovery_s >= 0 et downed_duration_s > 0")
	check(p.Revive.HoldS > 0 && p.Revive.RadiusM > 0 && p.Revive.Health >= 1 && p.Revive.Health <= p.MaxHealth,
		"player.json : revive (hold_s > 0, radius_m > 0, health entre 1 et max_health)")
	check(p.AssistBonus >= 0, "player.json : assist_bonus >= 0")
	check(p.Squad.MinPlayers >= 1 && p.Squad.MaxPlayers >= p.Squad.MinPlayers, "player.json : squad.min_players >= 1 et <= max_players")
	w := c.Weapons
	check(w.Falloff.EndRangeFactor > 1 && w.Falloff.MinDamageFactor > 0 && w.Falloff.MinDamageFactor <= 1 && w.MaxShotDistanceM > 0,
		"weapons.json : falloff (end_range_factor > 1, 0 < min_damage_factor <= 1) et max_shot_distance_m > 0")
	for _, name := range WeaponIDs {
		weapon := w.Weapons[name]
		check(weapon.EffectiveRangeM > 0 && weapon.ReloadS >= 0 && weapon.AmmoCrateRefill >= 0 && (weapon.ReserveMax == nil || *weapon.ReserveMax >= 0),
			"weapons.json : weapons.%s (effective_range_m > 0, reload_s, ammo_crate_refill et reserve_max >= 0)", name)
	}
	for _, name := range RobotTypes {
		robot := c.Robots.Robots[name]
		check(robot.DamagePerShot >= 0 && (robot.WeaponRangeM == nil || *robot.WeaponRangeM > 0),
			"robots.json : robots.%s (damage_per_shot >= 0, weapon_range_m > 0 ou null)", name)
		check(robot.Body.RadiusM > 0 && robot.Body.HeightM > 0 && robot.AimTimeS >= 0 && robot.ShotsPerBurst >= 1 && robot.ShotCooldownS >= 0,
			"robots.json : robots.%s (body, aim_time_s, shots_per_burst >= 1, shot_cooldown_s)", name)
	}
	check(c.Robots.Arrival.InvulnerableS >= 0 && c.Robots.BurstIntervalS >= 0, "robots.json : arrival.invulnerable_s et burst_interval_s >= 0")
	k := c.Pickups
	check(k.PickupRadiusM > 0 && k.DespawnS > 0 && k.Medkit.MaxActive >= 1 && k.Medkit.MinIntervalS >= 0 &&
		k.Medkit.HealFraction > 0 && k.AmmoCrate.MaxActive >= 1 && k.AmmoCrate.ReserveFractionBelow >= 0,
		"pickups.json : pickup_radius_m, despawn_s, medkit et ammo_crate")
	d := c.Spawn.NextGroupDelayS
	check(d.Min >= 0 && d.Max >= d.Min, "spawn.json : next_group_delay_s (0 <= min <= max)")
	return errs
}
