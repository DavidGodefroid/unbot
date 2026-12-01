package encounter

import (
	"math/big"
	"slices"

	"github.com/davidgodefroid/unbot/server/internal/balance"
)

// Règles de vraisemblance (docs/spec.md, section 6), telles qu'elles sont notées dans
// plausibility_flags.rule.
const (
	RuleKillCount      = "kill_count"               // plus de kills que de robots délivrés
	RuleUnknownRobot   = "unknown_robot"            // robot absent de la composition
	RuleDuplicateRobot = "duplicate_robot"          // robot détruit deux fois
	RuleWeaponLocked   = "weapon_locked"            // arme ni débloquée ni prêtée par la caisse
	RuleKillTime       = "kill_time"                // instants de kill hors de la durée ou décroissants
	RuleShotsFired     = "shots_fired"              // moins de tirs que les kills n'en demandent
	RuleMinDuration    = "min_duration"             // durée inférieure à points de vie / dégâts par seconde
	RuleElapsed        = "duration_exceeds_elapsed" // durée supérieure au temps écoulé depuis l'émission
)

// Kill est un robot détruit, dans le résumé de combat.
type Kill struct {
	RobotID   int64  `json:"robot_id"`
	Weapon    string `json:"weapon"`
	WeakPoint bool   `json:"weak_point"`
	AtMs      int64  `json:"at_ms"`
}

// Summary est le résumé de combat envoyé par rpc_complete_encounter.
type Summary struct {
	DurationMs  int64
	ShotsFired  int64
	Kills       []Kill
	DamageTaken int64
	Died        bool
}

// Violation est un contrôle de vraisemblance échoué.
type Violation struct {
	Rule   string
	Detail map[string]any
}

// CheckPlausibility applique les contrôles de la section 6 au résumé d'une rencontre et
// rend le premier qui échoue, nil si le résumé est vraisemblable. unlocked liste les armes
// débloquées du joueur ; elapsedMs est le temps écoulé depuis l'émission de la rencontre.
//
// Kills. Au plus un par robot délivré, sur des identifiants de la composition, sans
// doublon ; chaque arme est débloquée ou prêtée par la caisse d'arme de la rencontre ;
// les instants sont croissants (égaux admis) et ne dépassent pas la durée.
//
// Tirs. « Nombre de tirs cohérent avec les kills » : il faut au moins, pour chaque robot
// détruit, le nombre de balles qui le tue avec l'arme déclarée quand toutes touchent le
// point faible, soit ⌈vie ÷ (dégâts × multiplicateur de point faible)⌉. C'est une borne
// basse : la portée ne fait que baisser les dégâts.
//
// Durée minimale. « Somme des points de vie des robots divisée par les dégâts par
// seconde maximaux de l'arme la plus forte du joueur. » Les robots comptés sont ceux que
// le résumé déclare détruits : un joueur mort avant la fin n'a pas eu à retirer la vie
// des autres. Les dégâts par seconde maximaux d'une arme valent dégâts × cadence ×
// multiplicateur de point faible : « maximaux » veut dire que chaque balle touche le
// point faible, qui double les dégâts (annexe A) ; sans lui, un joueur honnête qui vise
// le point faible serait rejeté. L'arme la plus forte est celle dont ce produit est le
// plus grand parmi les armes débloquées et l'arme prêtée (fusil d'assaut : 14 × 9 × 2 =
// 252 ; fusil de précision : 120 × 0,7 × 2 = 168 ; pistolet : 20 × 3 × 2 = 120). Le
// rechargement n'est pas compté. Calcul en rationnels exacts.
func CheckPlausibility(cfg *balance.Config, composition Composition, summary Summary, unlocked []string, elapsedMs int64) *Violation {
	if len(summary.Kills) > len(composition.Robots) {
		return &Violation{RuleKillCount, map[string]any{"kills": len(summary.Kills), "robots": len(composition.Robots)}}
	}
	types := make(map[int64]string, len(composition.Robots))
	for _, robot := range composition.Robots {
		types[int64(robot.RobotID)] = robot.Type
	}
	available := slices.Clone(unlocked)
	for _, pickup := range composition.Pickups {
		if pickup.Weapon != "" {
			available = append(available, pickup.Weapon)
		}
	}
	weakPoint := cfg.Weapons.WeakPointMultiplier.MustRat()
	seen := make(map[int64]bool, len(summary.Kills))
	var health, minShots, previousAt int64
	for _, kill := range summary.Kills {
		robotType, found := types[kill.RobotID]
		switch {
		case !found:
			return &Violation{RuleUnknownRobot, map[string]any{"robot_id": kill.RobotID}}
		case seen[kill.RobotID]:
			return &Violation{RuleDuplicateRobot, map[string]any{"robot_id": kill.RobotID}}
		case !slices.Contains(available, kill.Weapon):
			return &Violation{RuleWeaponLocked, map[string]any{"robot_id": kill.RobotID, "weapon": kill.Weapon}}
		case kill.AtMs > summary.DurationMs || kill.AtMs < previousAt:
			return &Violation{RuleKillTime, map[string]any{"robot_id": kill.RobotID, "at_ms": kill.AtMs, "duration_ms": summary.DurationMs}}
		}
		seen[kill.RobotID], previousAt = true, kill.AtMs
		robotHealth := int64(cfg.Robots.Robots[robotType].Health)
		health += robotHealth
		// ⌈vie ÷ (dégâts × multiplicateur)⌉ balles.
		perBullet := new(big.Rat).Mul(big.NewRat(int64(cfg.Weapons.Weapons[kill.Weapon].Damage), 1), weakPoint)
		minShots += ceilQuo(big.NewRat(robotHealth, 1), perBullet)
	}
	if summary.ShotsFired < minShots {
		return &Violation{RuleShotsFired, map[string]any{"shots_fired": summary.ShotsFired, "min_shots": minShots}}
	}
	var maxDPS big.Rat
	for _, name := range available {
		weapon := cfg.Weapons.Weapons[name]
		dps := new(big.Rat).Mul(big.NewRat(int64(weapon.Damage), 1), weapon.FireRatePerS.MustRat())
		if dps.Mul(dps, weakPoint).Cmp(&maxDPS) > 0 {
			maxDPS.Set(dps)
		}
	}
	// Sans arme (profil sans déblocage) et sans kill, il n'y a rien à vérifier ; avec des
	// kills, le contrôle des armes a déjà échoué.
	if health > 0 {
		if minMs := ceilQuo(big.NewRat(health*1000, 1), &maxDPS); summary.DurationMs < minMs {
			return &Violation{RuleMinDuration, map[string]any{"duration_ms": summary.DurationMs, "min_duration_ms": minMs}}
		}
	}
	if summary.DurationMs > elapsedMs {
		return &Violation{RuleElapsed, map[string]any{"duration_ms": summary.DurationMs, "elapsed_ms": elapsedMs}}
	}
	return nil
}

// ceilQuo rend ⌈a ÷ b⌉ pour a ≥ 0 et b > 0.
func ceilQuo(a, b *big.Rat) int64 {
	q := new(big.Rat).Quo(a, b)
	ceil := new(big.Int).Add(q.Num(), new(big.Int).Sub(q.Denom(), big.NewInt(1)))
	return ceil.Quo(ceil, q.Denom()).Int64()
}
