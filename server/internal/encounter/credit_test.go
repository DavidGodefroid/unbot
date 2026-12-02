package encounter

import (
	"fmt"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// Le score ne dépend que de la composition délivrée et de l'ordre des kills : mêmes
// points que StreakScore.RegisterKill appelé robot après robot (Game.Core).
func TestCreditRecomputesTheScoreFromTheDeliveredComposition(t *testing.T) {
	f := newFixture(t)
	kills := func(ids ...int64) Summary {
		summary := Summary{}
		for _, id := range ids {
			summary.Kills = append(summary.Kills, Kill{RobotID: id, Weapon: "PISTOL"})
		}
		return summary
	}
	// Soldat, Éclaireur, Brute, Tireur d'élite, dans cet ordre puis dans l'ordre inverse :
	// 25 + 11 + 72 + 130 = 238 ; 100 + 66 + 12 + 32,5 arrondi à 33 = 211.
	for order, want := range map[string]int64{"1 2 3 4": 238, "4 3 2 1": 211} {
		var ids [4]int64
		_, _ = fmt.Sscan(order, &ids[0], &ids[1], &ids[2], &ids[3])
		p := &profile.State{}
		out := f.credit(p, group(), kills(ids[:]...))
		if out.Points != want || out.XPTotal != want || p.Streak != (score.Streak{Kills: 4, Score: want, Groups: 1}) ||
			p.BestStreak != want || p.TotalKills != 4 || out.Multiplier != 1.4 || out.StreakScore != want {
			t.Errorf("ordre %s : sortie %+v, profil %+v ; attendu %d points", order, out, p, want)
		}
	}
	// Plafond ×3 à partir du 21e robot, et déblocages : 8390 + 300 atteint le niveau 8.
	p := &profile.State{XP: 8390, Streak: score.Streak{Kills: 25, Score: 1000, Groups: 6}, BestStreak: 5000}
	out := f.credit(p, group(), kills(4))
	if out.Points != 300 || out.Level != 8 || fmt.Sprint(out.Unlocked) != "[SNIPER_RIFLE]" || out.Multiplier != 3 ||
		p.BestStreak != 5000 || p.Streak.Groups != 6 {
		t.Errorf("sortie %+v, profil %+v", out, p)
	}
	// Mort : la série atteinte est rendue et gardée comme record, puis remise à zéro.
	dead := kills(1, 2, 3, 4)
	dead.Died = true
	out = f.credit(p, group(), dead)
	if out.StreakScore != 1300+75+30+180+300 || p.BestStreak != 5000 || p.Streak != (score.Streak{}) || out.Multiplier != 1 || len(out.Unlocked) != 0 {
		t.Errorf("mort : sortie %+v, profil %+v", out, p)
	}
	// Un résumé partiel ou vide est crédité sans compter pour un groupe détruit : le budget
	// du groupe suivant ne monte pas.
	p = &profile.State{Streak: score.Streak{Kills: 2, Score: 40, Groups: 3}}
	if out := f.credit(p, group(), kills(1, 2, 3)); out.Points == 0 || p.Streak.Groups != 3 || p.Streak.Kills != 5 {
		t.Errorf("résumé partiel : sortie %+v, série %+v", out, p.Streak)
	}
	if f.credit(p, group(), Summary{}); p.Streak != (score.Streak{Kills: 5, Score: p.Streak.Score, Groups: 3}) {
		t.Errorf("résumé vide : série %+v", p.Streak)
	}
	p = &profile.State{}
	// Une composition vide ne compte pas pour un groupe détruit.
	if f.credit(p, Composition{}, Summary{}); p.Streak.Groups != 0 {
		t.Errorf("groupe vide compté : %+v", p.Streak)
	}
}
