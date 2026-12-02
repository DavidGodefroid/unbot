// Package score porte en Go le score de série et l'expérience de Game.Core
// (core/Runtime/Player : StreakScore, Progression, règles de README.md). Le serveur
// recalcule le score d'une rencontre avec les mêmes formules entières que le client :
// toute différence avec la version C# est un défaut.
package score

import (
	"math"

	"github.com/davidgodefroid/unbot/server/internal/balance"
)

// Scale est la précision des taux : dix-millièmes. Pas un réglage.
const Scale = 10000

// ToScaled convertit un taux de balance/ en dix-millièmes, comme StreakScore.ToScaled :
// la configuration C# porte des « float », le taux passe donc par la simple précision
// avant l'arrondi au plus proche (0,1 donne 1000).
func ToScaled(rate float64) int64 {
	return int64(math.Round(float64(float32(rate)) * Scale))
}

// roundedProduct rend (value × rateScaled + 5000) / 10000 en division entière : arrondi
// au plus proche, la demie vers le haut (25 × 1,1 = 27,5 donne 28).
func roundedProduct(value, rateScaled int64) int64 {
	return (value*rateScaled + Scale/2) / Scale
}

// Rules porte les règles de score : série (balance/player.json), points par robot
// (balance/robots.json) et expérience par point (balance/progression.json).
type Rules struct {
	bonusScaled, maxScaled, xpPerPointScaled, assistScaled int64
	points                                                 map[string]int
}

// NewRules lit les règles dans les réglages.
func NewRules(cfg *balance.Config) Rules {
	rules := Rules{
		bonusScaled:      ToScaled(cfg.Player.Streak.BonusPerKill),
		maxScaled:        ToScaled(cfg.Player.Streak.MaxMultiplier),
		xpPerPointScaled: ToScaled(cfg.Progression.XPPerPoint),
		assistScaled:     ToScaled(cfg.Player.AssistBonus),
		points:           make(map[string]int, len(cfg.Robots.Robots)),
	}
	for name, robot := range cfg.Robots.Robots {
		rules.points[name] = robot.Points
	}
	return rules
}

// MultiplierScaled rend, en dix-millièmes, le multiplicateur appliqué au prochain robot
// détruit quand la série en compte déjà kills : min(plafond, 1 + bonus × kills). Le premier
// robot d'une série rapporte ×1,0, le deuxième ×1,1 ; le plafond ×3 vaut à partir du 21e.
func (r Rules) MultiplierScaled(kills int) int64 {
	return min(r.maxScaled, Scale+r.bonusScaled*int64(kills))
}

// Multiplier rend le même multiplicateur en décimal, pour la sortie des RPC.
func (r Rules) Multiplier(kills int) float64 {
	return float64(r.MultiplierScaled(kills)) / Scale
}

// KillPoints rend les points d'un robot détruit quand la série compte déjà kills robots
// (StreakScore.RegisterKill) : points du type × multiplicateur, arrondi au plus proche.
// Comme en C#, le résultat sature à la valeur maximale d'un int de 32 bits.
func (r Rules) KillPoints(robotType string, kills int) int {
	return int(min(math.MaxInt32, roundedProduct(int64(r.points[robotType]), r.MultiplierScaled(kills))))
}

// AssistPoints rend le bonus d'assistance versé à un coéquipier quand le tireur marque
// killPoints, multiplicateur compris (StreakScore.AssistPoints) : même arrondi, saturé
// comme en C#.
func (r Rules) AssistPoints(killPoints int) int {
	return int(min(math.MaxInt32, roundedProduct(int64(max(0, killPoints)), r.assistScaled)))
}

// XP rend l'expérience gagnée pour des points marqués (Progression.AddPoints) :
// (points × xp_per_point + 0,5) arrondi de la même façon.
func (r Rules) XP(points int) int64 {
	return roundedProduct(int64(points), r.xpPerPointScaled)
}

// AddXP ajoute gained à total ; le total sature au lieu de déborder, comme en C#.
func AddXP(total, gained int64) int64 {
	if gained > math.MaxInt64-total {
		return math.MaxInt64
	}
	return total + gained
}

// Streak est la série en cours d'un joueur.
type Streak struct {
	// Kills compte les robots détruits depuis le début de la série.
	Kills int `json:"kills"`
	// Score est le score de la série.
	Score int64 `json:"score"`
	// Groups compte les groupes entièrement détruits dans la série : il fixe le rang du
	// groupe suivant (« wave ») et entre dans son budget d'apparition.
	Groups int `json:"groups"`
}

// RegisterKill ajoute un robot détruit à la série et rend les points marqués : le
// multiplicateur est appliqué avant l'incrément.
func (s *Streak) RegisterKill(rules Rules, robotType string) int {
	points := rules.KillPoints(robotType, s.Kills)
	s.Kills++
	s.Score += int64(points)
	return points
}

// RegisterAssist ajoute à la série le bonus d'assistance d'un robot détruit par un
// coéquipier qui a marqué killPoints, et le rend. Il compte dans le score de la série sans
// faire monter son multiplicateur (StreakScore.RegisterAssist).
func (s *Streak) RegisterAssist(rules Rules, killPoints int) int {
	points := rules.AssistPoints(killPoints)
	s.Score += int64(points)
	return points
}
