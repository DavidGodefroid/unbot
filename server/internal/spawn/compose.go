package spawn

import (
	"math"
	"slices"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/pcg"
)

// Type de l'objet « caisse d'arme » dans docs/rpc.md.
const weaponCrateType = "WEAPON_CRATE"

// Robot est un robot d'un groupe, tel que le contrat le décrit (docs/rpc.md).
type Robot struct {
	RobotID int    `json:"robot_id"`
	Type    string `json:"type"`
}

// Pickup est un objet à placer. Weapon n'est rempli que pour une caisse d'arme.
type Pickup struct {
	PickupID int    `json:"pickup_id"`
	Type     string `json:"type"`
	Weapon   string `json:"weapon,omitempty"`
}

// IsAllowed dit si un type de robot peut apparaître : niveau minimal du joueur, ou menace
// suffisante pour les types qui ont cette dérogation (GroupComposer.IsAllowed).
func IsAllowed(robot balance.Robot, playerLevel, threatLevel int) bool {
	return playerLevel >= robot.MinPlayerLevel ||
		(robot.MinThreatOverride != nil && threatLevel >= *robot.MinThreatOverride)
}

// composer est l'état de GroupComposer.State.
type composer struct {
	cfg        *balance.Config
	tier       balance.AreaTier
	allowed    []string // types autorisés, dans l'ordre de RobotType
	candidates []string
	cheapest   int
	remaining  int
	guaranteed bool
	robots     []Robot
}

func (c *composer) add(robotType string) {
	c.remaining -= c.cfg.Robots.Robots[robotType].SpawnCost
	c.guaranteed = c.guaranteed || slices.Contains(c.cfg.Spawn.GuaranteedTypes, robotType)
	c.robots = append(c.robots, Robot{RobotID: len(c.robots) + 1, Type: robotType})
}

// addRandom tire un candidat : un tirage sur le nombre de candidats, même s'il n'y en a qu'un.
func (c *composer) addRandom(random *pcg.Source) {
	c.add(c.candidates[random.IntRange(0, int32(len(c.candidates)))]) //nolint:gosec // quatre types au plus
}

// collect remplit les candidats : d'abord ceux qui laissent atteindre le minimum du
// palier au coût le moins cher, sinon tout type payable (le budget prime sur le minimum).
func (c *composer) collect(guaranteedOnly bool) int {
	c.candidates = c.candidates[:0]
	if len(c.robots) >= c.tier.MaxRobots {
		return 0
	}
	reserve := int64(max(0, c.tier.MinRobots-len(c.robots)-1)) * int64(c.cheapest)
	for pass := 0; pass < 2 && len(c.candidates) == 0; pass++ {
		for _, robotType := range c.allowed {
			cost := c.cfg.Robots.Robots[robotType].SpawnCost
			affordable := cost <= c.remaining && (pass == 1 || int64(c.remaining-cost) >= reserve)
			if affordable && (!guaranteedOnly || slices.Contains(c.cfg.Spawn.GuaranteedTypes, robotType)) {
				c.candidates = append(c.candidates, robotType)
			}
		}
	}
	return len(c.candidates)
}

// Compose rend le groupe, identifiants 1 à n (GroupComposer.Compose). Ordre des tirages :
//
//  1. les gardes d'une caisse d'arme, sans tirage ;
//  2. si aucun robot garanti (Éclaireur ou Soldat) n'est déjà là, un tirage parmi les types garantis ;
//  3. un tirage par robot tant que le budget et le plafond du palier le permettent.
//
// guarded est faux si la garde était demandée et que le budget ou le plafond ne la permet
// pas : le groupe est alors composé sans garde et l'appelant retire la caisse.
func Compose(cfg *balance.Config, tier balance.AreaTier, budget, playerLevel, threatLevel int, guardWeaponCrate bool, random *pcg.Source) (robots []Robot, guarded bool) {
	// Comme en C#, « aucun type autorisé » laisse le coût minimal à la valeur maximale d'un int.
	c := &composer{cfg: cfg, tier: tier, remaining: budget, cheapest: math.MaxInt32, robots: []Robot{}}
	for _, robotType := range balance.RobotTypes {
		if robot := cfg.Robots.Robots[robotType]; IsAllowed(robot, playerLevel, threatLevel) {
			c.allowed = append(c.allowed, robotType)
			c.cheapest = min(c.cheapest, robot.SpawnCost)
		}
	}
	guarded = true
	if guardWeaponCrate {
		crate := cfg.Pickups.WeaponCrate
		guarded = crate.MinGuards <= tier.MaxRobots && crate.MinGuards*cfg.Robots.Robots[crate.GuardType].SpawnCost <= budget
		for i := 0; guarded && i < crate.MinGuards; i++ {
			c.add(crate.GuardType)
		}
	}
	if !c.guaranteed && c.collect(true) > 0 {
		c.addRandom(random)
	}
	for c.collect(false) > 0 {
		c.addRandom(random)
	}
	return c.robots, guarded
}

// RollWeaponCrate tire la caisse d'arme du groupe (EncounterGenerator.RollWeaponCrate) et
// rend l'arme prêtée, ou "" sans caisse. Un Float32 est toujours tiré, quel que soit le
// niveau ; s'il donne une caisse, un IntRange choisit parmi les armes prêtables non
// débloquées, dans l'ordre de WeaponId. Toutes débloquées : pas de caisse, pas de tirage.
func RollWeaponCrate(cfg *balance.Config, playerLevel int, unlockedWeapons []string, random *pcg.Source) string {
	crate := cfg.Pickups.WeaponCrate
	draw := random.Float32()
	// La chance est comparée en simple précision, comme le « float » de la configuration C#.
	if playerLevel < crate.MinPlayerLevel || draw >= float32(crate.ChancePerGroup) {
		return ""
	}
	var loanable []string
	for _, weapon := range balance.WeaponIDs {
		if _, lent := crate.LoanAmmo[weapon]; lent && !slices.Contains(unlockedWeapons, weapon) {
			loanable = append(loanable, weapon)
		}
	}
	if len(loanable) == 0 {
		return ""
	}
	return loanable[random.IntRange(0, int32(len(loanable)))] //nolint:gosec // trois armes au plus
}

// Encounter est le contenu d'une rencontre : groupe de robots et objets à placer.
type Encounter struct {
	Robots  []Robot
	Pickups []Pickup
}

// Generate compose une rencontre comme EncounterGenerator.Generate, avec un générateur
// neuf sur la graine : palier, budget, tirage de la caisse d'arme, puis groupe. La caisse
// n'est gardée que si sa garde a pu être placée.
func Generate(cfg *balance.Config, seed uint64, playableAreaM2 float32, threatLevel, playerLevel, groupsDestroyedInStreak, playerCount int, unlockedWeapons []string) (Encounter, error) {
	tier := TierFor(cfg.Spawn.AreaTiers, playableAreaM2)
	budget, err := Budget(cfg.Spawn.BudgetFactors, tier.BaseBudget, threatLevel, playerLevel, groupsDestroyedInStreak, playerCount)
	if err != nil {
		return Encounter{}, err
	}
	random := pcg.New(seed)
	crate := RollWeaponCrate(cfg, playerLevel, unlockedWeapons, random)
	robots, guarded := Compose(cfg, tier, budget, playerLevel, threatLevel, crate != "", random)
	encounter := Encounter{Robots: robots, Pickups: []Pickup{}}
	if crate != "" && guarded {
		encounter.Pickups = append(encounter.Pickups, Pickup{PickupID: 1, Type: weaponCrateType, Weapon: crate})
	}
	return encounter, nil
}
