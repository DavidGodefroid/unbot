package encounter

import (
	"context"
	"strings"
	"testing"
	"time"
)

func (m *memoryStore) Expire(_ context.Context, now time.Time) (int64, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var count int64
	for _, record := range m.records {
		if m.fail["Expire"] == nil && record.Status == StatusIssued && record.ExpiresAt.Before(now) {
			record.Status = StatusExpired
			count++
		}
	}
	return count, m.fail["Expire"]
}

func (m *memoryStore) ClearCells(_ context.Context, issuedBefore time.Time) (int64, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var count int64
	for _, record := range m.records {
		if m.fail["ClearCells"] == nil && record.Cell != "" && record.IssuedAt.Before(issuedBefore) {
			record.Cell = ""
			count++
		}
	}
	return count, m.fail["ClearCells"]
}

func TestSweepExpiresEncountersAndClearsCells(t *testing.T) {
	f := newFixture(t)
	old, done := f.issue(player), f.issue(player)
	f.complete(t, player, summaryJSON(done, ""))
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
	f.now = f.now.Add(time.Second)
	sweep(1, 0)
	if f.store.records[old].Status != StatusExpired || f.store.records[done].Status != StatusCompleted {
		t.Errorf("états %s et %s", f.store.records[old].Status, f.store.records[done].Status)
	}
	if out, _ := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(old, "")); code(out) != "EXPIRED" {
		t.Errorf("complétion d'une rencontre expirée par la tâche : %v", out)
	}
	// 24 h juste après l'émission : les cellules restent. Passé 24 h : effacées, quel que
	// soit l'état de la rencontre ; une rencontre plus récente garde la sienne.
	f.now = f.store.records[old].IssuedAt.Add(24*time.Hour - time.Second)
	recent := f.issue(player)
	f.now = f.now.Add(time.Second)
	sweep(0, 0)
	f.now = f.now.Add(time.Second)
	sweep(0, 2)
	if f.store.records[old].Cell != "" || f.store.records[done].Cell != "" || f.store.records[recent].Cell != sampleCell {
		t.Errorf("cellules après 24 h : %q, %q, %q", f.store.records[old].Cell, f.store.records[done].Cell, f.store.records[recent].Cell)
	}
	sweep(0, 0)
}

func TestSweepFailuresAreIndependent(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	f.now = f.now.Add(25 * time.Hour)
	f.store.fail["Expire"] = errBoom
	if _, cleared, err := f.Sweep(context.Background()); err == nil || !strings.Contains(err.Error(), "expiration") || cleared != 1 {
		t.Errorf("expiration en panne : %d cellule(s) effacée(s), %v", cleared, err)
	}
	f.store.fail["Expire"], f.store.fail["ClearCells"] = nil, errBoom
	if expired, _, err := f.Sweep(context.Background()); err == nil || !strings.Contains(err.Error(), "cellules") || expired != 1 {
		t.Errorf("effacement en panne : %d expirée(s), %v", expired, err)
	}
	if f.store.records[id].Status != StatusExpired {
		t.Errorf("état %s", f.store.records[id].Status)
	}
}
