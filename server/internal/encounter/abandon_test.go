package encounter

import (
	"context"
	"strings"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/profile"
)

// staleProfiles rend à Load un profil lu avant un crédit qui arrive juste après.
type staleProfiles struct {
	Profiles
	stale profile.Stored
}

func (s staleProfiles) Load(context.Context, string) (*profile.Stored, error) {
	copied := s.stale
	return &copied, nil
}

// Un crédit qui croise l'abandon l'emporte : la rencontre que la demande vient de fermer
// « expired » redevient « completed » avec son résultat, et la série n'est pas remise à zéro.
func TestCreditCrossingAnAbandonWins(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	f.store.fail["Close"] = errBoom
	f.complete(t, player, summaryJSON(id, ""))
	f.store.fail["Close"] = nil
	// La demande a lu le profil avant le crédit : elle ne sait pas que la rencontre est créditée.
	f.Profiles = staleProfiles{f.profiles, profile.Stored{}}
	if _, wave := f.request(t, player); wave != "1" {
		t.Errorf("vague %s", wave)
	}
	stored := f.profiles.profiles[player]
	if f.store.records[id].Status != StatusCompleted || !strings.Contains(string(f.store.results[id]), `"points":38`) || stored.Streak.Kills != 2 || stored.XP != 38 {
		t.Errorf("état %s, résultat %s, profil %+v", f.store.records[id].Status, f.store.results[id], stored)
	}
}

// Profil en panne après l'abandon : panne interne ; la demande suivante remet la série à zéro.
func TestAbandonSurvivesAProfileFailure(t *testing.T) {
	f := newFixture(t)
	f.complete(t, player, summaryJSON(f.issue(player), ""))
	f.request(t, player)
	f.profiles.failUpdate = errBoom
	if out, err := f.call(t, f.HandleRequestEncounter, player, smallRoom); err == nil {
		t.Fatalf("profil en panne à l'abandon : %v, attendu une panne interne", out)
	}
	f.profiles.failUpdate = nil
	if _, wave := f.request(t, player); wave != "1" || f.profiles.profiles[player].Streak.Kills != 0 || f.statuses(player)[StatusIssued] != 1 {
		t.Errorf("demande suivante : vague %s, série %+v, états %v", wave, f.profiles.profiles[player].Streak, f.statuses(player))
	}
}
