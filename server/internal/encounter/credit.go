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
	StreakScore int64    `json:"streak_score"` // score de la série ; après une mort, voir credit
	Multiplier  float64  `json:"multiplier"`   // multiplicateur du prochain robot détruit
	Unlocked    []string `json:"unlocked"`     // armes débloquées par cette rencontre
}

// credit applique une rencontre validée à l'état du joueur et rend la sortie du RPC. Le
// score est recalculé à partir de la composition délivrée et de l'ordre des kills, avec
// les règles de StreakScore et de Progression (Game.Core) : chaque robot rapporte ses
// points multipliés par la série en cours, et autant d'expérience que xp_per_point le veut.
//
// Le groupe compte pour la série s'il est entièrement détruit sans que le joueur meure.
// Un résumé partiel ou vide est accepté et crédité (limite assumée de la v1, voir la
// documentation du paquet), mais « groupes détruits » n'avance pas : le budget du groupe
// suivant ne monte pas. Le score de la série est gardé dans best_streak si elle est classée
// (pas de rencontre de niveau D, ADR 0016) ; à la mort, la série retombe à zéro.
//
// Sortie après une mort (docs/rpc.md ne le précise pas) : streak_score est le score que la
// série a atteint avant la remise à zéro, celui que le client affiche à l'écran de mort et
// qui est proposé au classement de la meilleure série ; multiplier vaut 1.0, celui du
// prochain robot détruit, puisque la série suivante repart de zéro.
//
// Armes prêtées : la caisse d'arme d'une rencontre prête son arme jusqu'à la mort du
// joueur (annexe A). Le serveur ne sait pas si la caisse a été ramassée : dès qu'elle est
// délivrée, l'arme est admise, et elle le reste pour les rencontres suivantes de la série.
func (s *Service) credit(p *profile.State, composition Composition, summary Summary) Completed {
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
	p.KeepBest()
	out.StreakScore = p.Streak.Score
	switch {
	case summary.Died:
		p.EndStreak()
	case len(summary.Kills) == len(composition.Robots) && len(composition.Robots) > 0:
		p.Streak.Groups++
	}
	if !summary.Died {
		p.LoanedWeapons = lent(p.LoanedWeapons, composition)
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

// lent rend les armes prêtées au joueur pendant une rencontre : celles de la série en
// cours et celle de la caisse d'arme de la composition. La liste rendue est neuve.
func lent(loaned []string, composition Composition) []string {
	out := slices.Clone(loaned)
	for _, pickup := range composition.Pickups {
		if pickup.Weapon != "" && !slices.Contains(out, pickup.Weapon) {
			out = append(out, pickup.Weapon)
		}
	}
	return out
}

// arsenals rend, pour chaque kill du résumé, les armes dont le joueur disposait avant
// lui : armes débloquées par l'expérience acquise jusque-là, recalculée kill par kill
// comme Progression.AddPoints (Game.Core), et armes prêtées. Une arme débloquée par un
// kill sert donc dès le kill suivant de la même rencontre. Un élément de plus que les
// kills ferme la liste : les armes disponibles après le dernier, donc à la fin du combat.
func (s *Service) arsenals(p *profile.State, composition Composition, kills []Kill) [][]string {
	types := make(map[int64]string, len(composition.Robots))
	for _, robot := range composition.Robots {
		types[int64(robot.RobotID)] = robot.Type
	}
	loaned := lent(p.LoanedWeapons, composition)
	xp, streak := p.XP, p.Streak
	out := make([][]string, len(kills)+1)
	for i := range out {
		out[i] = s.Table.UnlockedWeapons(s.Table.Level(xp))
		for _, weapon := range loaned {
			if !slices.Contains(out[i], weapon) {
				out[i] = append(out[i], weapon)
			}
		}
		if i < len(kills) {
			xp = score.AddXP(xp, s.Rules.XP(streak.RegisterKill(s.Rules, types[kills[i].RobotID])))
		}
	}
	return out
}
