package encounter

import (
	"slices"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// Completed est la sortie de rpc_complete_encounter, sans « api_version ».
type Completed struct {
	Points      int64    `json:"points"`       // points de la rencontre, multiplicateur compris
	XPTotal     int64    `json:"xp_total"`     // expérience cumulée après la rencontre
	Level       int      `json:"level"`        //
	StreakScore int64    `json:"streak_score"` // score de la série ; si le joueur est mort, celui qu'elle a atteint
	Multiplier  float64  `json:"multiplier"`   // multiplicateur du prochain robot détruit
	Unlocked    []string `json:"unlocked"`     // armes débloquées par cette rencontre
}

// credit applique une rencontre validée au profil et rend la sortie du RPC. Le score est
// recalculé à partir de la composition délivrée et de l'ordre des kills, avec les règles
// de StreakScore et de Progression (Game.Core) : chaque robot rapporte ses points
// multipliés par la série en cours, et autant d'expérience que xp_per_point le veut.
// Le groupe compte pour la série s'il est entièrement détruit sans que le joueur meure ;
// à la mort, le score de la série est gardé dans best_streak puis la série retombe à zéro.
func (s *Service) credit(p *profile.Stored, composition Composition, summary Summary) Completed {
	types := make(map[int64]string, len(composition.Robots))
	for _, robot := range composition.Robots {
		types[int64(robot.RobotID)] = robot.Type
	}
	before := s.Table.UnlockedWeapons(s.Table.Level(p.XP))
	var out Completed
	for _, kill := range summary.Kills {
		points := p.Streak.RegisterKill(s.Rules, types[kill.RobotID])
		out.Points += int64(points)
		p.XP = score.AddXP(p.XP, s.Rules.XP(points))
	}
	p.TotalKills += int64(len(summary.Kills))
	p.BestStreak = max(p.BestStreak, p.Streak.Score)
	out.StreakScore = p.Streak.Score
	switch {
	case summary.Died:
		p.Streak = score.Streak{}
	case len(summary.Kills) == len(composition.Robots) && len(composition.Robots) > 0:
		p.Streak.Groups++
	}
	out.XPTotal, out.Level = p.XP, s.Table.Level(p.XP)
	out.Multiplier = s.Rules.Multiplier(p.Streak.Kills)
	out.Unlocked = []string{}
	for _, weapon := range s.Table.UnlockedWeapons(out.Level) {
		if !slices.Contains(before, weapon) {
			out.Unlocked = append(out.Unlocked, weapon)
		}
	}
	return out
}
