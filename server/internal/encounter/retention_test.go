package encounter

import (
	"context"
	"strings"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

func TestSweepExpiresEncountersAndClearsCells(t *testing.T) {
	f := newFixture(t)
	done := f.issue(player)
	f.complete(t, player, summaryJSON(done, ""))
	old := f.issue(player)
	sweep := func(wantExpired, wantCleared int64) {
		t.Helper()
		expired, cleared, err := f.Sweep(context.Background())
		if err != nil || expired != wantExpired || cleared != wantCleared {
			t.Errorf("à %s : %d expirée(s), %d cellule(s) effacée(s), %v ; attendu %d et %d",
				f.now.Format(time.TimeOnly), expired, cleared, err, wantExpired, wantCleared)
		}
	}
	// Une heure juste après l'émission : rien. Passé l'heure : la rencontre jamais terminée
	// expire, celle qui est terminée garde son état.
	f.now = f.store.records[old].ExpiresAt
	sweep(0, 0)
	if f.profiles.profiles[player].Streak.Kills != 2 {
		t.Fatalf("série avant l'expiration : %+v", f.profiles.profiles[player].Streak)
	}
	f.now = f.now.Add(time.Second)
	sweep(1, 0)
	if f.store.records[old].Status != StatusExpired || f.store.records[done].Status != StatusCompleted {
		t.Errorf("états %s et %s", f.store.records[old].Status, f.store.records[done].Status)
	}
	// B4 : une rencontre délivrée qui n'est pas complétée termine la série, comme une mort.
	if stored := f.profiles.profiles[player]; stored.Streak != (score.Streak{}) || stored.XP != 38 || stored.BestStreak != 38 {
		t.Errorf("profil après l'expiration : %+v ; attendu une série à zéro, l'expérience et le record gardés", stored)
	}
	if out, _ := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(old, "")); code(out) != "EXPIRED" {
		t.Errorf("complétion d'une rencontre expirée par la tâche : %v", out)
	}
	sweep(0, 0)
	// 24 h juste après l'émission : les cellules restent. Passé 24 h : effacées, quel que
	// soit l'état de la rencontre, avec la composition qui en dérive (point 9) ; une
	// rencontre plus récente garde les siennes.
	f.now = f.store.records[done].IssuedAt.Add(24 * time.Hour)
	recent := f.issue(player)
	sweep(0, 0)
	f.now = f.store.records[old].IssuedAt.Add(24*time.Hour + time.Second)
	sweep(0, 2)
	for _, id := range []string{old, done} {
		if record := f.store.records[id]; record.Cell != "" || len(record.Composition.Robots) != 0 {
			t.Errorf("après 24 h : cellule %q, composition %+v", record.Cell, record.Composition)
		}
	}
	if record := f.store.records[recent]; record.Cell != sampleCell || len(record.Composition.Robots) != 2 {
		t.Errorf("rencontre récente : cellule %q, composition %+v", record.Cell, record.Composition)
	}
	sweep(0, 0)
}

// Une rencontre échue que le profil a déjà créditée (fermeture restée en suspens) n'est
// pas abandonnée : la tâche finit de la fermer, la série continue.
func TestSweepFinishesACreditedEncounter(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	f.store.fail["Close"] = errBoom
	if out := f.complete(t, player, summaryJSON(id, "")); code(out) != "" || f.store.records[id].Status != StatusIssued {
		t.Fatalf("crédit sans fermeture : %v, état %s", out, f.store.records[id].Status)
	}
	f.store.fail["Close"] = nil
	f.now = f.now.Add(2 * time.Hour)
	if expired, _, err := f.Sweep(context.Background()); err != nil || expired != 0 {
		t.Fatalf("Sweep : %d expirée(s), %v", expired, err)
	}
	stored := f.profiles.profiles[player]
	if f.store.records[id].Status != StatusCompleted || stored.Streak.Kills != 2 || stored.XP != 38 ||
		f.boards.weekly[player] != 38 || f.cells.kills[sampleCell] != 2 {
		t.Errorf("état %s, profil %+v, classement %v, kills de cellule %v", f.store.records[id].Status, stored, f.boards.weekly, f.cells.kills)
	}
}

func TestSweepFailuresAreIndependent(t *testing.T) {
	passes := map[string]string{"Overdue": "expiration", "ExpireStale": "expiration", "Pending": "dérivées", "ClearCells": "cellules", "Flagged": "signalés"}
	for method, label := range passes {
		f := newFixture(t)
		id := f.issue(player)
		f.now = f.now.Add(25 * time.Hour)
		f.store.fail[method] = errBoom
		expired, cleared, err := f.Sweep(context.Background())
		if err == nil || !strings.Contains(err.Error(), label) || (expired == 1) == (method == "Overdue") || (cleared == 1) == (method == "ClearCells") {
			t.Errorf("%s en panne : %d expirée(s), %d cellule(s) effacée(s), %v", method, expired, cleared, err)
		}
		if want := map[bool]string{true: StatusIssued, false: StatusExpired}[method == "Overdue"]; f.store.records[id].Status != want {
			t.Errorf("%s en panne : état %s", method, f.store.records[id].Status)
		}
	}
	// Profil ou fermeture en panne : la rencontre reste à régler, la passe continue.
	f := newFixture(t)
	f.profiles.profiles[player] = &profile.Stored{Streak: score.Streak{Kills: 5}}
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Hour)
	f.profiles.failUpdate = errBoom
	if expired, _, err := f.Sweep(context.Background()); err != nil || expired != 0 || f.store.records[id].Status != StatusIssued || len(f.warnings) != 1 {
		t.Errorf("profil en panne : %d expirée(s), %v, avertissements %q", expired, err, f.warnings)
	}
	f.profiles.failUpdate, f.store.fail["Close"] = nil, errBoom
	if expired, _, err := f.Sweep(context.Background()); err != nil || expired != 0 || f.profiles.profiles[player].Streak.Kills != 0 {
		t.Errorf("fermeture en panne : %d expirée(s), %v", expired, err)
	}
	// Profil injoignable pendant 24 h (compte supprimé) : la rencontre est fermée d'office.
	gone := newFixture(t)
	stuck := gone.issue(player)
	gone.profiles.failUpdate = errBoom
	for i, want := range []string{StatusIssued, StatusExpired} {
		hours := 24 + 2*i
		gone.now = gone.store.records[stuck].IssuedAt.Add(time.Duration(hours) * time.Hour)
		if _, _, err := gone.Sweep(context.Background()); err != nil || gone.store.records[stuck].Status != want {
			t.Errorf("profil injoignable depuis %d h : %v, état %s, attendu %s", hours, err, gone.store.records[stuck].Status, want)
		}
	}
	// La série n'est remise à zéro qu'une fois : la passe suivante ferme seulement.
	f.store.fail["Close"] = nil
	f.profiles.profiles[player].Streak.Kills = 3
	if expired, _, err := f.Sweep(context.Background()); err != nil || expired != 1 || f.profiles.profiles[player].Streak.Kills != 3 {
		t.Errorf("fermeture reprise : %d expirée(s), %v, série %+v", expired, err, f.profiles.profiles[player].Streak)
	}
}
