package encounter

import (
	"math"
	"math/rand/v2"
	"slices"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/score"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// timeEpsilon est la tolérance des minuteries de PlayerArsenal (Game.Core).
const timeEpsilon = 1e-4

// honestFight joue un combat avec les règles de tir de PlayerArsenal.Tick
// (core/Runtime/Combat/PlayerArsenal.cs) : une minuterie de cadence par arme, qui garde
// au plus un pas d'avance et conserve sa phase d'un tir au suivant ; une seule arme
// équipée ; un changement d'arme pendant lequel rien ne tire. Ce qui ralentit un vrai
// joueur est laissé de côté (chargeurs, rechargements, munitions des armes prêtées) :
// le joueur simulé est au moins aussi rapide que n'importe quel joueur honnête.
type honestFight struct {
	f       *fixture
	random  *rand.Rand
	dt      float64 // pas de simulation, en secondes
	profile profile.Stored
	loaned  []string
	// Politique du joueur : chance de toucher, de toucher le point faible, de changer
	// d'arme sans raison à chaque pas, et attente au-delà de laquelle il préfère changer
	// d'arme plutôt qu'attendre la cadence.
	hit, weak, fidget, patience float64

	cooldown         map[string]float64
	equipped         string
	switchRemaining  float64
	switching        bool
	shots, switches  int64
	unlockedInFight  bool
	weakPointBullets int64
}

func (h *honestFight) available() []string {
	weapons := h.f.Table.UnlockedWeapons(h.f.Table.Level(h.profile.XP))
	for _, weapon := range h.loaned {
		if !slices.Contains(weapons, weapon) {
			weapons = append(weapons, weapon)
		}
	}
	return weapons
}

// tick avance d'un pas et rend vrai si une balle est partie. wanted est l'arme que le
// joueur veut en main.
func (h *honestFight) tick(wanted string) bool {
	for name, cooldown := range h.cooldown {
		h.cooldown[name] = math.Max(cooldown-h.dt, -h.dt)
	}
	if h.switching {
		h.switchRemaining -= h.dt
		h.switching = h.switchRemaining > timeEpsilon
	}
	if wanted != h.equipped {
		h.equipped, h.switching = wanted, true
		h.switchRemaining, _ = h.f.Balance.Weapons.SwitchTimeS.MustRat().Float64()
		h.switches++
	}
	if h.switching || h.cooldown[h.equipped] > timeEpsilon {
		return false
	}
	carried := 0.0
	if h.cooldown[h.equipped] > -h.dt {
		carried = h.cooldown[h.equipped]
	}
	rate, _ := h.f.Balance.Weapons.Weapons[h.equipped].FireRatePerS.MustRat().Float64()
	h.cooldown[h.equipped] = carried + 1/rate
	h.shots++
	return true
}

// choose rend l'arme que le joueur veut en main à ce pas : celle qu'il a, sauf s'il doit
// attendre sa cadence plus longtemps que sa patience alors qu'une autre arme sera prête
// à la fin du changement ; il prend alors celle qui frappe le plus fort.
func (h *honestFight) choose() string {
	weapons := h.available()
	if h.random.Float64() < h.fidget {
		return weapons[h.random.IntN(len(weapons))]
	}
	if h.switching || h.cooldown[h.equipped] <= h.patience {
		return h.equipped
	}
	switchTime, _ := h.f.Balance.Weapons.SwitchTimeS.MustRat().Float64()
	best := h.equipped
	for _, weapon := range weapons {
		ready := h.cooldown[weapon] <= switchTime
		if weapon != h.equipped && ready && (best == h.equipped || h.damage(weapon) > h.damage(best)) {
			best = weapon
		}
	}
	return best
}

func (h *honestFight) damage(weapon string) float64 {
	return float64(h.f.Balance.Weapons.Weapons[weapon].Damage)
}

// play détruit les robots dans l'ordre de la composition, jusqu'au dernier ou jusqu'à la
// mort du joueur après dieAfter kills (négatif : il survit). Le chronomètre part au
// premier pas, où la première balle peut partir : c'est le résumé le plus court possible.
func (h *honestFight) play(composition Composition, dieAfter int) Summary {
	weapons := h.available()
	h.cooldown = map[string]float64{}
	for _, weapon := range balance.WeaponIDs {
		h.cooldown[weapon] = -h.dt
	}
	h.equipped = weapons[h.random.IntN(len(weapons))]
	weakPoint, _ := h.f.Balance.Weapons.WeakPointMultiplier.MustRat().Float64()
	summary := Summary{Died: dieAfter >= 0}
	step := 0
	for i, robot := range composition.Robots {
		if i == dieAfter {
			break
		}
		health := float64(h.f.Balance.Robots.Robots[robot.Type].Health)
		for ; health > 0; step++ {
			if !h.tick(h.choose()) || h.random.Float64() >= h.hit {
				continue
			}
			bullet, weak := h.damage(h.equipped), h.random.Float64() < h.weak
			if weak {
				bullet *= weakPoint
				h.weakPointBullets++
			}
			if health -= bullet; health <= 0 {
				atMs := int64(math.Round(float64(step) * h.dt * 1000))
				summary.Kills = append(summary.Kills, Kill{RobotID: int64(robot.RobotID), Weapon: h.equipped, WeakPoint: weak, AtMs: atMs})
				before := len(h.available())
				h.profile.XP = score.AddXP(h.profile.XP, h.f.Rules.XP(h.profile.Streak.RegisterKill(h.f.Rules, robot.Type)))
				h.unlockedInFight = h.unlockedInFight || len(h.available()) > before
				summary.DurationMs = atMs
			}
		}
	}
	summary.ShotsFired = h.shots
	return summary
}

// Point 5 : aucune borne ne rejette un joueur honnête. 12 000 combats tirés d'une graine
// fixe, toutes armes, points faibles, changements d'arme, armes prêtées et armes
// débloquées en cours de combat ; un tiers des joueurs est parfait (chaque balle au point
// faible, changement d'arme dès qu'il rapporte), ce qui frôle les bornes.
func TestNoHonestFightIsRejected(t *testing.T) {
	f := newFixture(t)
	random := rand.New(rand.NewPCG(2026, 18))
	steps := []float64{1.0 / 120, 1.0 / 60, 1.0 / 30, 1.0 / 20}
	const fights = 12000
	var switched, unlocked, weak, loans, deaths, kills int
	for n := range fights {
		h := &honestFight{f: f, random: random, dt: steps[random.IntN(len(steps))], hit: 1, weak: 1}
		// Expérience : souvent à quelques points d'un déblocage (niveaux 3 et 8).
		switch random.IntN(4) {
		case 0:
			h.profile.XP = f.Table.TotalXP(3) - int64(random.IntN(120))
		case 1:
			h.profile.XP = f.Table.TotalXP(8) - int64(random.IntN(400))
		default:
			h.profile.XP = int64(random.IntN(12000))
		}
		h.profile.Streak.Kills = random.IntN(30)
		composition := Composition{Pickups: []spawn.Pickup{}}
		for id := range 1 + random.IntN(12) {
			composition.Robots = append(composition.Robots, spawn.Robot{RobotID: id + 1, Type: balance.RobotTypes[random.IntN(4)]})
		}
		// Armes prêtées : par la série en cours, ou par la caisse de cette rencontre.
		for _, weapon := range []string{"ASSAULT_RIFLE", "SNIPER_RIFLE"} {
			switch random.IntN(6) {
			case 0:
				h.profile.LoanedWeapons = append(h.profile.LoanedWeapons, weapon)
			case 1:
				composition.Pickups = append(composition.Pickups, spawn.Pickup{PickupID: 1, Type: "WEAPON_CRATE", Weapon: weapon})
			}
		}
		h.loaned = lent(h.profile.LoanedWeapons, composition)
		if n%3 != 0 {
			h.hit, h.weak = 0.5+random.Float64()/2, random.Float64()
			h.fidget = random.Float64() * 0.02
		}
		h.patience = []float64{0, 0.05, 0.2, 0.5, 2}[random.IntN(5)]
		dieAfter := -1
		if random.IntN(5) == 0 {
			dieAfter = random.IntN(len(composition.Robots) + 1)
		}
		before := h.profile
		summary := h.play(composition, dieAfter)
		arsenals := f.arsenals(&before, composition, summary.Kills)
		if v := CheckPlausibility(f.Balance, composition, summary, arsenals, summary.DurationMs); v != nil {
			t.Fatalf("combat honnête n° %d rejeté : %+v\npas %v, profil %+v, composition %+v\nrésumé %+v", n, v, h.dt, before, composition, summary)
		}
		kills += len(summary.Kills)
		for i, flag := range []bool{h.switches > 0, h.unlockedInFight, h.weakPointBullets > 0, len(h.loaned) > 0, summary.Died} {
			if flag {
				*[]*int{&switched, &unlocked, &weak, &loans, &deaths}[i]++
			}
		}
	}
	// Le tirage couvre bien ce qu'il annonce.
	t.Logf("%d combats, %d kills ; changements d'arme %d, déblocage en cours %d, points faibles %d, armes prêtées %d, morts %d",
		fights, kills, switched, unlocked, weak, loans, deaths)
	for label, count := range map[string]int{"changement d'arme": switched, "déblocage en cours de combat": unlocked, "point faible": weak, "arme prêtée": loans, "mort": deaths} {
		if count < fights/50 {
			t.Errorf("%s : %d combats seulement sur %d", label, count, fights)
		}
	}
}
