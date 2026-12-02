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
	RuleWeaponLocked   = "weapon_locked"            // arme ni débloquée ni prêtée au moment du kill
	RuleKillTime       = "kill_time"                // instants de kill hors de la durée ou décroissants
	RuleShotsFired     = "shots_fired"              // moins de tirs que les kills n'en demandent
	RuleShotsExcess    = "shots_excess"             // plus de tirs que la cadence n'en permet dans la durée
	RuleMinDuration    = "min_duration"             // durée trop courte pour retirer la vie des robots détruits
	RuleFireRate       = "fire_rate"                // durée trop courte pour tirer le minimum de balles
	RuleElapsed        = "duration_exceeds_elapsed" // durée supérieure au temps écoulé depuis l'émission
)

// Tolérances des contrôles de temps. Ce ne sont pas des réglages d'équilibrage : elles
// couvrent ce que le serveur ne peut pas connaître du client.
const (
	// cadenceToleranceMs s'ajoute à la durée déclarée avant de la comparer aux cadences
	// de tir. PlayerArsenal (Game.Core) avance par pas : une arme prête garde au plus un
	// pas d'avance, si bien que n tirs d'une arme tiennent dans (n − 1) intervalles moins
	// un pas, et le client arrondit ses durées à la milliseconde. 100 ms couvrent, avec de
	// la marge, un pas de simulation de 50 ms (20 par seconde), le plus long que le
	// générateur de combats honnêtes des tests essaie.
	cadenceToleranceMs = 100
	// switchSlackMs est retiré du temps de changement d'arme : la minuterie de
	// PlayerArsenal tolère un dix-millième de seconde à chaque bout.
	switchSlackMs = 1
	// elapsedToleranceMs s'ajoute au temps écoulé depuis l'émission. L'instant d'émission
	// est une borne : le client chronomètre depuis le début du combat, forcément après,
	// et le serveur reçoit le résumé après la fin. Une durée honnête ne dépasse donc pas
	// le temps écoulé ; la tolérance couvre la dérive de l'horloge du téléphone sur une
	// heure et l'arrondi des deux horloges.
	elapsedToleranceMs = 2000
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
// rend le premier qui échoue, nil si le résumé est vraisemblable. arsenals[i] liste les
// armes dont le joueur disposait avant le kill n° i (Service.arsenals) : une arme
// débloquée par un kill sert dès le suivant ; son dernier élément liste celles de la fin
// du combat. elapsedMs est le temps écoulé depuis l'émission de la rencontre.
//
// Chaque borne est la plus permissive qui reste vraie pour tout joueur honnête : le
// serveur ne voit ni les tirs ni les changements d'arme, seulement les kills. Il suppose
// donc partout le meilleur cas : chaque balle touche le point faible, à portée utile,
// sans rechargement ni panne de munitions. « weak_point » et l'arme d'un kill ne
// décrivent que la dernière balle ; ils ne disent rien des précédentes, tirées peut-être
// avec une autre arme. Le générateur de combats honnêtes des tests vérifie ces bornes.
//
// Kills. Au plus un par robot délivré, sur des identifiants de la composition, sans
// doublon ; l'arme du kill est disponible à cet instant ; les instants sont croissants
// (égaux admis) et ne dépassent pas la durée.
//
// Tirs. « Nombre de tirs cohérent avec les kills » : chaque robot détruit demande au
// moins ⌈vie ÷ dégâts de la meilleure balle⌉ tirs, la meilleure balle étant celle de
// l'arme disponible qui frappe le plus fort, point faible compris.
//
// Durée minimale. « Somme des points de vie des robots divisée par les dégâts par
// seconde maximaux de l'arme la plus forte du joueur » : voir maxDamage, qui en est la
// forme exacte (la première balle part à l'instant zéro, et changer d'arme permet de
// placer une balle forte entre deux rafales). Seuls les robots détruits comptent.
//
// Cadence. Deux tirs qui se suivent sont séparés par l'intervalle de l'arme ou par un
// changement d'arme : le minimum de tirs demande (tirs − 1) fois le plus court des deux.
func CheckPlausibility(cfg *balance.Config, composition Composition, summary Summary, arsenals [][]string, elapsedMs int64) *Violation {
	if len(summary.Kills) > len(composition.Robots) {
		return &Violation{RuleKillCount, map[string]any{"kills": len(summary.Kills), "robots": len(composition.Robots)}}
	}
	types := make(map[int64]string, len(composition.Robots))
	for _, robot := range composition.Robots {
		types[int64(robot.RobotID)] = robot.Type
	}
	seen := make(map[int64]bool, len(summary.Kills))
	var health, minShots, previousAt int64
	var available []gun
	for i, kill := range summary.Kills {
		robotType, found := types[kill.RobotID]
		var weapons []string
		if i < len(arsenals) {
			weapons = arsenals[i]
		}
		switch {
		case !found:
			return &Violation{RuleUnknownRobot, map[string]any{"robot_id": kill.RobotID}}
		case seen[kill.RobotID]:
			return &Violation{RuleDuplicateRobot, map[string]any{"robot_id": kill.RobotID}}
		case !slices.Contains(weapons, kill.Weapon):
			return &Violation{RuleWeaponLocked, map[string]any{"robot_id": kill.RobotID, "weapon": kill.Weapon}}
		case kill.AtMs > summary.DurationMs || kill.AtMs < previousAt:
			return &Violation{RuleKillTime, map[string]any{"robot_id": kill.RobotID, "at_ms": kill.AtMs, "duration_ms": summary.DurationMs}}
		}
		seen[kill.RobotID], previousAt = true, kill.AtMs
		robotHealth := int64(cfg.Robots.Robots[robotType].Health)
		health += robotHealth
		// L'arme du kill en fait partie : la liste n'est jamais vide.
		available = guns(cfg, weapons)
		best := available[0].bullet
		for _, g := range available {
			if g.bullet.Cmp(best) > 0 {
				best = g.bullet
			}
		}
		minShots += ceilQuo(big.NewRat(robotHealth, 1), best)
	}
	if summary.ShotsFired < minShots {
		return &Violation{RuleShotsFired, map[string]any{"shots_fired": summary.ShotsFired, "min_shots": minShots}}
	}
	if len(arsenals) > 0 {
		if most := maxShots(cfg, arsenals[len(arsenals)-1], summary.DurationMs); summary.ShotsFired > most {
			return &Violation{RuleShotsExcess, map[string]any{"shots_fired": summary.ShotsFired, "max_shots": most, "duration_ms": summary.DurationMs}}
		}
	}
	// Sans kill, il n'y a ni vie retirée ni tir à justifier. Sinon, available liste les
	// armes d'avant le dernier kill : ce que lui débloque n'a pas pu servir.
	if len(summary.Kills) > 0 {
		window := big.NewRat(summary.DurationMs+cadenceToleranceMs, 1)
		switchMs := new(big.Rat).Mul(cfg.Weapons.SwitchTimeS.MustRat(), big.NewRat(1000, 1))
		if switchMs.Sub(switchMs, big.NewRat(switchSlackMs, 1)).Sign() < 0 {
			switchMs.SetInt64(0)
		}
		if damage := maxDamage(available, window, switchMs); damage.Cmp(big.NewRat(health, 1)) < 0 {
			most, _ := damage.Float64()
			return &Violation{RuleMinDuration, map[string]any{"duration_ms": summary.DurationMs, "health": health, "max_damage": most}}
		}
		gap := available[0].interval
		for _, g := range available[1:] {
			if g.interval.Cmp(gap) < 0 {
				gap = g.interval
			}
		}
		if len(available) > 1 && switchMs.Cmp(gap) < 0 {
			gap = switchMs
		}
		if needed := new(big.Rat).Mul(big.NewRat(minShots-1, 1), gap); needed.Cmp(window) > 0 {
			return &Violation{RuleFireRate, map[string]any{
				"duration_ms": summary.DurationMs, "min_shots": minShots,
				"min_duration_ms": ceilQuo(needed, big.NewRat(1, 1)) - cadenceToleranceMs,
			}}
		}
	}
	if summary.DurationMs > elapsedMs+elapsedToleranceMs {
		return &Violation{RuleElapsed, map[string]any{"duration_ms": summary.DurationMs, "elapsed_ms": elapsedMs}}
	}
	return nil
}

// maxShots majore les tirs d'un combat de durationMs millisecondes avec ces armes : pas
// plus que la cadence ne le permet. Chaque arme a sa propre minuterie (PlayerArsenal) :
// n tirs d'une arme s'étalent sur (n − 1) intervalles, soit 1 + ⌊fenêtre ÷ intervalle⌋
// tirs par arme disponible, comme si le joueur tirait de toutes sans jamais recharger ni
// perdre de temps à en changer. S'y ajoute le plus grand chargeur : la marge pour ce que
// le compteur du client a pu prendre hors du chronomètre du combat.
func maxShots(cfg *balance.Config, weapons []string, durationMs int64) int64 {
	window := big.NewRat(durationMs+cadenceToleranceMs, 1)
	var shots int64
	magazine := 0
	for _, g := range guns(cfg, weapons) {
		shots += 1 + floorQuo(window, g.interval)
	}
	for _, name := range weapons {
		magazine = max(magazine, cfg.Weapons.Weapons[name].Magazine)
	}
	return shots + int64(magazine)
}

// gun est une arme vue par les contrôles : dégâts d'une balle au point faible, et
// millisecondes entre deux tirs.
type gun struct {
	bullet, interval *big.Rat
}

func guns(cfg *balance.Config, names []string) []gun {
	weakPoint := cfg.Weapons.WeakPointMultiplier.MustRat()
	out := make([]gun, 0, len(names))
	for _, name := range names {
		weapon := cfg.Weapons.Weapons[name]
		out = append(out, gun{
			bullet:   new(big.Rat).Mul(big.NewRat(int64(weapon.Damage), 1), weakPoint),
			interval: new(big.Rat).Quo(big.NewRat(1000, 1), weapon.FireRatePerS.MustRat()),
		})
	}
	return out
}

// maxDamage majore les dégâts qu'un joueur honnête inflige en window millisecondes avec
// ces armes, d'après PlayerArsenal (Game.Core) : chaque arme a sa propre cadence, une
// seule est équipée, et en changer prend switchMs pendant lesquelles rien ne tire.
// Deux majorants sont vrais, le plus petit est rendu :
//
//   - par arme : n tirs d'une même arme s'étalent sur (n − 1) intervalles, donc chaque
//     arme tire au plus 1 + ⌊window ÷ intervalle⌋ balles ;
//   - par rafale : une suite de tirs d'une arme inflige une balle, puis au plus les
//     dégâts par seconde de l'arme la plus forte pendant le temps qu'elle occupe ; chaque
//     changement d'arme coûte switchMs à ce rythme et rapporte une balle de plus, ce qui
//     ne profite qu'aux balles plus fortes que ce coût (le fusil de précision), dont le
//     nombre est borné par leur propre cadence. Soit, avec D les dégâts par milliseconde
//     de l'arme la plus forte : D × (window + switchMs) + Σ max(0, balle − D × switchMs)
//     × (1 + ⌊window ÷ intervalle⌋).
//
// Avec une seule arme, le premier vaut exactement (1 + ⌊window ÷ intervalle⌋) balles :
// la règle de la spec, à ceci près que la première balle part à l'instant zéro. Avec le
// pistolet et le fusil d'assaut, le second vaut 252 par seconde : la règle de la spec.
func maxDamage(available []gun, window, switchMs *big.Rat) *big.Rat {
	rate := new(big.Rat)
	for _, g := range available {
		if perMs := new(big.Rat).Quo(g.bullet, g.interval); perMs.Cmp(rate) > 0 {
			rate = perMs
		}
	}
	perWeapon := new(big.Rat)
	perBurst := new(big.Rat).Mul(rate, new(big.Rat).Add(window, switchMs))
	switchCost := new(big.Rat).Mul(rate, switchMs)
	for _, g := range available {
		shots := big.NewRat(1+floorQuo(window, g.interval), 1)
		perWeapon.Add(perWeapon, new(big.Rat).Mul(g.bullet, shots))
		if gain := new(big.Rat).Sub(g.bullet, switchCost); gain.Sign() > 0 {
			perBurst.Add(perBurst, gain.Mul(gain, shots))
		}
	}
	if perBurst.Cmp(perWeapon) < 0 {
		return perBurst
	}
	return perWeapon
}

// floorQuo rend ⌊a ÷ b⌋ pour a ≥ 0 et b > 0.
func floorQuo(a, b *big.Rat) int64 {
	q := new(big.Rat).Quo(a, b)
	return new(big.Int).Quo(q.Num(), q.Denom()).Int64()
}

// ceilQuo rend ⌈a ÷ b⌉ pour a ≥ 0 et b > 0.
func ceilQuo(a, b *big.Rat) int64 {
	q := new(big.Rat).Quo(a, b)
	ceil := new(big.Int).Add(q.Num(), new(big.Int).Sub(q.Denom(), big.NewInt(1)))
	return ceil.Quo(ceil, q.Denom()).Int64()
}
