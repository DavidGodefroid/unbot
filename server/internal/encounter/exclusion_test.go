package encounter

import (
	"context"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// B4 : une rencontre rejetée n'est pas complétée, elle termine la série comme une mort.
// Sans cela, un résumé falsifié après un combat perdu garderait le multiplicateur.
func TestRejectionEndsTheStreak(t *testing.T) {
	f := newFixture(t)
	f.profiles.profiles[player] = &profile.Stored{XP: 500, BestStreak: 400, LoanedWeapons: []string{"SNIPER_RIFLE"}, Streak: score.Streak{Kills: 20, Score: 400, Groups: 4}}
	id := f.issue(player)
	if out := f.complete(t, player, forged(id)); code(out) != "IMPLAUSIBLE" {
		t.Fatalf("résumé falsifié : %v", out)
	}
	stored := f.profiles.profiles[player]
	if stored.Streak != (score.Streak{}) || len(stored.LoanedWeapons) != 0 || stored.XP != 500 || stored.BestStreak != 400 {
		t.Errorf("profil après un rejet : %+v ; attendu une série à zéro, l'expérience et le record gardés", stored)
	}
	out, _ := f.call(t, f.HandleRequestEncounter, player, `{"playable_area_m2":12,"device_tier":"A"}`)
	if show(out["wave"]) != "1" {
		t.Errorf("vague après un rejet : %v", out["wave"])
	}
}

// Point 8 : le retrait des classements d'un exclu est retenté tant qu'il n'a pas abouti,
// à la complétion suivante comme par la tâche de rétention.
func TestLeaderboardRemovalIsRetriedUntilItSucceeds(t *testing.T) {
	for _, retry := range []string{"complétion", "rétention"} {
		f := newFixture(t)
		f.complete(t, player, summaryJSON(f.issue(player), ""))
		f.boards.failRemove = errBoom
		for range 3 {
			f.complete(t, player, forged(f.issue(player)))
		}
		stored := f.profiles.profiles[player]
		if !stored.ExcludedFromLeaderboards || !stored.LeaderboardRemovalPending || f.boards.weekly[player] != 38 {
			t.Fatalf("retrait en panne : profil %+v, classement %v", stored, f.boards.weekly)
		}
		// Toujours en panne : le retrait reste à faire.
		if _, _, err := f.Sweep(context.Background()); err != nil || !f.profiles.profiles[player].LeaderboardRemovalPending {
			t.Fatalf("retrait encore en panne : %v", err)
		}
		f.boards.failRemove = nil
		if retry == "complétion" {
			f.complete(t, player, summaryJSON(f.issue(player), ""))
		} else if _, _, err := f.Sweep(context.Background()); err != nil {
			t.Fatal(err)
		}
		stored = f.profiles.profiles[player]
		if stored.LeaderboardRemovalPending || len(f.boards.weekly) != 0 || len(f.boards.best) != 0 {
			t.Errorf("retrait retenté par la %s : profil %+v, classements %v / %v", retry, stored, f.boards.weekly, f.boards.best)
		}
		// Abouti : il n'est plus refait.
		removed := len(f.boards.removed)
		f.complete(t, player, summaryJSON(f.issue(player), ""))
		if _, _, err := f.Sweep(context.Background()); err != nil || len(f.boards.removed) != removed {
			t.Errorf("retrait refait après avoir abouti : %v, %v", err, f.boards.removed)
		}
	}
}

// Point 8 : l'exclusion est revérifiée au moment d'écrire. Un compte exclu pendant qu'une
// de ses rencontres écrit dans les classements, retrait déjà passé, n'y est pas réinscrit.
func TestExcludedAccountIsNotRelistedByAConcurrentSubmission(t *testing.T) {
	f := newFixture(t)
	f.boards.beforeSubmit = func() {
		// Entre la vérification et l'écriture : exclusion et retrait par un autre appel.
		f.profiles.mu.Lock()
		defer f.profiles.mu.Unlock()
		f.profiles.profiles[player].ExcludedFromLeaderboards = true
	}
	if out := f.complete(t, player, summaryJSON(f.issue(player), "")); code(out) != "" {
		t.Fatalf("rencontre honnête : %v", out)
	}
	if len(f.boards.weekly) != 0 || len(f.boards.best) != 0 || len(f.boards.removed) != 1 || f.profiles.profiles[player].LeaderboardRemovalPending {
		t.Errorf("exclu réinscrit par une soumission concurrente : %v / %v, retraits %v", f.boards.weekly, f.boards.best, f.boards.removed)
	}
	// Même course, retrait en panne : il reste noté à faire.
	f = newFixture(t)
	f.boards.failRemove = errBoom
	f.boards.beforeSubmit = func() {
		f.profiles.mu.Lock()
		defer f.profiles.mu.Unlock()
		f.profiles.profiles[player].ExcludedFromLeaderboards = true
	}
	f.complete(t, player, summaryJSON(f.issue(player), ""))
	if !f.profiles.profiles[player].LeaderboardRemovalPending {
		t.Error("retrait en panne après une soumission concurrente : non noté dans le profil")
	}
}
