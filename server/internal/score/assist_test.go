package score

import (
	"math"
	"testing"
)

// Mêmes vecteurs que StreakScoreTests (Game.Core) : 30 % des points du tireur, arrondi au
// plus proche, la demie vers le haut, sans monter le multiplicateur du coéquipier.
func TestAssistVectors(t *testing.T) {
	rules := NewRules(loadConfig(t))
	for killPoints, want := range map[int]int{10: 3, 25: 8, 28: 8, 100: 30, 300: 90, 0: 0, math.MaxInt32: 644245094} {
		if got := rules.AssistPoints(killPoints); got != want {
			t.Errorf("AssistPoints(%d) = %d, attendu %d", killPoints, got, want)
		}
	}
	shooter := Streak{Kills: 1}
	var teammate Streak
	points := shooter.RegisterKill(rules, "MARKSMAN") // 100 × 1,1
	if got := teammate.RegisterAssist(rules, points); got != 33 || teammate.Score != 33 || teammate.Kills != 0 {
		t.Errorf("assistance = %d, série du coéquipier = %+v", got, teammate)
	}
}
