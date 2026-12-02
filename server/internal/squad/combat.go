package squad

import (
	"math"
	"slices"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/balance"
)

// jitterS est l'avance qu'un message peut prendre sur le précédent du même client en
// traversant le réseau (docs/spec.md, section 5 : jouable jusqu'à 200 ms de latence). La
// cadence et le rechargement sont jugés sur l'heure d'arrivée au serveur : deux tirs
// espacés de 333 ms au pistolet peuvent arriver à 100 ms l'un de l'autre. Tolérance
// réseau, pas un réglage de jeu.
const jitterS = 0.3

// Codes de MatchError (opcode 16) : exactement ceux de docs/rpc.md, section « Erreurs de
// match » (ADR 0008, point 1).
const (
	ErrInvalidMessage   = "INVALID_MESSAGE"
	ErrRateLimited      = "RATE_LIMITED"
	ErrNotHost          = "NOT_HOST"
	ErrWrongPhase       = "WRONG_PHASE"
	ErrNotAlive         = "NOT_ALIVE"
	ErrDuplicateShot    = "DUPLICATE_SHOT"
	ErrWeaponLocked     = "WEAPON_LOCKED"
	ErrFireRate         = "FIRE_RATE"
	ErrNoAmmo           = "NO_AMMO"
	ErrUnknownRobot     = "UNKNOWN_ROBOT"
	ErrRobotDestroyed   = "ROBOT_DESTROYED"
	ErrImplausible      = "IMPLAUSIBLE_DISTANCE"
	ErrUnknownShot      = "UNKNOWN_SHOT"
	ErrUnknownPickup    = "UNKNOWN_PICKUP"
	ErrPickupTooFar     = "PICKUP_TOO_FAR"
	ErrPickupRefused    = "PICKUP_REFUSED"
	ErrPlacementRefused = "PLACEMENT_REFUSED"
)

// shotDamage rend les dégâts entiers d'une balle du joueur, comme Game.Core :
// WeaponDamage.Compute (base, baisse au-delà de la portée utile, point faible) puis
// GameSimulation.RoundDamage. Tout est calculé en simple précision, comme en C# ; chaque
// produit est converti pour interdire une multiplication-addition fusionnée.
func shotDamage(weapons balance.Weapons, weapon balance.Weapon, distance float32, weakPoint bool) int {
	start := float32(weapon.EffectiveRangeM)
	end := float32(start * float32(weapons.Falloff.EndRangeFactor))
	floor := float32(weapons.Falloff.MinDamageFactor)
	factor := float32(1)
	switch {
	case distance <= start:
	case distance >= end:
		factor = floor
	default:
		t := (distance - start) / (end - start)
		factor = 1 + float32((floor-1)*t)
	}
	damage := float32(float32(weapon.Damage) * factor)
	if weakPoint {
		multiplier, _ := weapons.WeakPointMultiplier.MustRat().Float32()
		damage = float32(damage * multiplier)
	}
	if damage <= 0 {
		return 0
	}
	return max(1, int(math.Floor(float64(damage+0.5))))
}

// gun est l'état d'une arme d'un joueur vu du serveur.
type gun struct {
	cfg      balance.Weapon
	magazine int
	reserve  int // sans objet si cfg.ReserveMax est nil (réserve illimitée)
	loaned   bool
	tokens   float64 // seau de cadence
	refilled time.Time
	lastShot time.Time
}

// arsenal suit les armes d'un joueur pour juger ses ShotClaim (PlayerArsenal de
// Game.Core) : une arme débloquée commence chargeur plein et réserve vide.
//
// Le client ne déclare pas ses rechargements : le serveur admet qu'un chargeur a été
// rechargé dès que l'arme est restée sans tirer pendant son temps de rechargement (moins
// la tolérance réseau). Un client ne peut donc pas tirer plus d'un chargeur sans cette
// pause, ni plus de balles que chargeur et réserve n'en contiennent.
//
// Changement d'arme (ADR 0008, point 3) : current est l'arme en main, déduite de
// PlayerState.weapon et de ShotClaim.weapon ; un tir d'une autre arme moins de
// switch_time_s (moins la tolérance réseau) après le dernier tir ou le dernier changement
// est refusé, comme un tir de l'arme prise en main moins de switch_time_s après.
type arsenal struct {
	weapons    balance.Weapons
	guns       map[string]*gun
	current    string
	switchedAt time.Time // dernier changement déclaré par PlayerState
	lastShot   time.Time // dernier tir admis, toutes armes
}

// switchTo note l'arme en main déclarée par un PlayerState. La première ne compte pas
// comme un changement.
func (a *arsenal) switchTo(weapon string, now time.Time) {
	if weapon != a.current && a.guns[weapon] != nil {
		if a.current != "" {
			a.switchedAt = now
		}
		a.current = weapon
	}
}

// switching dit si un tir de weapon à now tombe pendant un changement d'arme.
func (a *arsenal) switching(weapon string, now time.Time) bool {
	switchS, _ := a.weapons.SwitchTimeS.MustRat().Float64()
	since := a.switchedAt // arme en main : seul un changement déclaré la retient
	if weapon != a.current && a.current != "" && a.lastShot.After(since) {
		since = a.lastShot // autre arme : le changement commence après le dernier tir
	}
	return !since.IsZero() && now.Sub(since).Seconds() < switchS-jitterS
}

func newArsenal(weapons balance.Weapons, unlocked []string) *arsenal {
	a := &arsenal{weapons: weapons, guns: map[string]*gun{}}
	a.unlock(unlocked)
	return a
}

// unlock ajoute les armes débloquées qui manquent, chargeur plein. Une arme prêtée qui se
// débloque est gardée telle quelle et n'est plus retirée à la mort.
func (a *arsenal) unlock(weapons []string) {
	for _, name := range weapons {
		if g := a.guns[name]; g != nil {
			g.loaned = false
			continue
		}
		cfg := a.weapons.Weapons[name]
		a.guns[name] = &gun{cfg: cfg, magazine: cfg.Magazine, tokens: bucketSize(cfg)}
	}
}

func bucketSize(cfg balance.Weapon) float64 {
	rate, _ := cfg.FireRatePerS.MustRat().Float64()
	return 1 + rate*jitterS
}

// fire juge un tir de weapon reçu à now ; il rend "" et décompte la balle s'il est admis,
// le code de MatchError sinon, sans rien décompter.
func (a *arsenal) fire(weapon string, now time.Time) string {
	g := a.guns[weapon]
	if g == nil {
		return ErrWeaponLocked
	}
	if a.switching(weapon, now) {
		return ErrFireRate
	}
	rate, _ := g.cfg.FireRatePerS.MustRat().Float64()
	if !g.refilled.IsZero() {
		g.tokens = min(bucketSize(g.cfg), g.tokens+now.Sub(g.refilled).Seconds()*rate)
	}
	g.refilled = now
	if g.tokens < 1 {
		return ErrFireRate
	}
	if !g.lastShot.IsZero() && now.Sub(g.lastShot).Seconds() >= g.cfg.ReloadS-jitterS {
		a.reload(g)
	}
	if g.magazine == 0 {
		return ErrNoAmmo
	}
	g.tokens--
	g.magazine--
	g.lastShot, a.lastShot = now, now
	if weapon != a.current {
		a.current, a.switchedAt = weapon, time.Time{}
	}
	return ""
}

func (a *arsenal) reload(g *gun) {
	needed := g.cfg.Magazine - g.magazine
	if g.cfg.ReserveMax != nil {
		needed = min(needed, g.reserve)
		g.reserve -= needed
	}
	g.magazine += needed
}

// reserveFraction rend la part de réserve de weapon, 1 pour une arme sans réserve limitée
// ou absente (PlayerArsenal.ReserveFraction).
func (a *arsenal) reserveFraction(weapon string) float64 {
	g := a.guns[weapon]
	if g == nil || g.cfg.ReserveMax == nil || *g.cfg.ReserveMax == 0 {
		return 1
	}
	return float64(g.reserve) / float64(*g.cfg.ReserveMax)
}

// addAmmoCrate ajoute l'apport d'une caisse à la réserve de chaque arme, plafonnée ; faux
// si rien n'a été ajouté (PlayerArsenal.AddAmmoCrate).
func (a *arsenal) addAmmoCrate() bool {
	added := false
	for _, g := range a.guns {
		if g.cfg.ReserveMax != nil {
			before := g.reserve
			g.reserve = min(before+g.cfg.AmmoCrateRefill, *g.cfg.ReserveMax)
			added = added || g.reserve > before
		}
	}
	return added
}

// loan prête weapon avec ammo munitions, chargeur d'abord (PlayerArsenal.LoanWeapon).
// Faux, sans effet, si l'arme est déjà débloquée.
func (a *arsenal) loan(weapon string, ammo int) bool {
	g := a.guns[weapon]
	if g != nil && !g.loaned {
		return false
	}
	loaded := 0
	if g == nil {
		cfg := a.weapons.Weapons[weapon]
		g = &gun{cfg: cfg, loaned: true, tokens: bucketSize(cfg)}
		a.guns[weapon] = g
		loaded = min(ammo, cfg.Magazine)
	}
	g.magazine += loaded
	g.reserve = min(g.reserve+ammo-loaded, ptrOr(g.cfg.ReserveMax, 0))
	return true
}

// onDeath retire les armes prêtées (PlayerArsenal.OnPlayerDeath).
func (a *arsenal) onDeath() {
	for name, g := range a.guns {
		if g.loaned {
			delete(a.guns, name)
		}
	}
}

// loaned rend les armes prêtées, dans l'ordre de WeaponId.
func (a *arsenal) loaned() []string {
	var out []string
	for _, name := range balance.WeaponIDs {
		if g := a.guns[name]; g != nil && g.loaned {
			out = append(out, name)
		}
	}
	return slices.Clip(out)
}

func ptrOr[T any](p *T, fallback T) T {
	if p == nil {
		return fallback
	}
	return *p
}
