package encounter

import (
	"context"
	"errors"
	"reflect"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// La tâche de rétention constate l'échéance : la rencontre passe à « expired » et la
// série de son joueur se termine, d'un bloc. La cellule et la composition sont effacées
// après 24 h.
func TestSweepExpiresEncountersAndClearsCells(t *testing.T) {
	f := newFixture(t)
	streak := profile.State{XP: 700, BestStreak: 150, Streak: score.Streak{Kills: 6, Score: 120, Groups: 2}, LoanedWeapons: []string{"SNIPER_RIFLE"}}
	for _, userID := range []string{player, otherUser} {
		state := streak
		state.UserID = userID
		f.store.players[userID] = &state
	}
	old, done := f.issue(player), f.issue(player) // 25 h : échue, cellule à effacer ; terminée : intacte
	f.store.records[done].Status = StatusCompleted
	f.now = f.now.Add(23*time.Hour + 30*time.Minute)
	recent := f.issue(otherUser) // 1 h 30 : échue, cellule gardée
	squad := f.issue("")         // rencontre d'escouade échue : pas de joueur
	f.now = f.now.Add(time.Hour)
	fresh := f.issue("9f8b6c1e-0d2a-4c3b-8e7f-1a2b3c4d5e6f") // 30 min : intacte
	f.now = f.now.Add(30 * time.Minute)

	expired, cleared, err := f.Sweep(context.Background())
	if err != nil || expired != 3 || cleared != 2 {
		t.Fatalf("passe : %d expirée(s), %d cellule(s) effacée(s), %v ; attendu 3, 2", expired, cleared, err)
	}
	for id, want := range map[string]string{old: "expired  0", done: "completed  0", recent: "expired " + sampleCell + " 2", squad: "expired " + sampleCell + " 2", fresh: "issued " + sampleCell + " 2"} {
		record := f.store.records[id]
		if got := show(record.Status, record.Cell, len(record.Composition.Robots)); got != want {
			t.Errorf("rencontre %s : %q, attendu %q", id, got, want)
		}
	}
	// Abandon : la série des deux joueurs est terminée, le reste est gardé, la copie suit.
	for _, userID := range []string{player, otherUser} {
		want := profile.State{UserID: userID, XP: 700, BestStreak: 150}
		if !reflect.DeepEqual(f.state(userID), want) || !reflect.DeepEqual(f.mirror.objects[userID], want) {
			t.Errorf("état de %s après l'échéance : %+v, copie %+v", userID, f.state(userID), f.mirror.objects[userID])
		}
	}
	if len(f.store.pending) != 0 || len(f.boards.weekly) != 0 {
		t.Errorf("file %v, classements %v", f.store.pending, f.boards.weekly)
	}
	// Une seconde passe ne trouve plus rien, et une rencontre expirée le reste.
	if expired, cleared, err := f.Sweep(context.Background()); err != nil || expired != 0 || cleared != 0 {
		t.Errorf("seconde passe : %d, %d, %v", expired, cleared, err)
	}
	if out := f.complete(t, otherUser, summaryJSON(recent, "")); code(out) != "EXPIRED" {
		t.Errorf("complétion d'une rencontre expirée par la tâche : %v", out)
	}
}

// Une rencontre réglée entre la liste des échues et son verrou n'est pas touchée.
func TestExpireRechecksUnderTheLock(t *testing.T) {
	f := newFixture(t)
	before := profile.State{UserID: player, XP: 38, Streak: score.Streak{Kills: 2, Score: 38, Groups: 1}}
	f.store.players[player] = cloneState(&before)
	id := f.issue(player)
	late := f.now.Add(2 * time.Hour)
	for _, status := range []string{StatusCompleted, StatusRejected, StatusExpired} {
		f.store.records[id].Status = status
		if expired, err := f.expire(context.Background(), OverdueEncounter{ID: id, UserID: player}, late); expired || err != nil || f.store.records[id].Status != status || !reflect.DeepEqual(f.state(player), before) {
			t.Errorf("rencontre %s : expirée %v, %v, état %+v", status, expired, err, f.state(player))
		}
	}
	// Pas encore échue, ou inconnue : rien non plus.
	f.store.records[id].Status = StatusIssued
	for _, target := range []string{id, "7c9e6679-7425-40de-944b-e07fc1f90ae7"} {
		if expired, err := f.expire(context.Background(), OverdueEncounter{ID: target, UserID: player}, f.now); expired || err != nil || len(f.store.pending) != 0 {
			t.Errorf("rencontre %s : expirée %v, %v", target, expired, err)
		}
	}
}

// Les passes sont indépendantes, et une expiration en panne n'écrit rien à moitié : elle
// est refaite à la passe suivante.
func TestSweepFailuresAreIndependent(t *testing.T) {
	for _, method := range []string{"Overdue", "ClearCells", "PendingUsers", "Account", "Encounter", "Player", "SavePlayer", "Enqueue", "Close", "Commit"} {
		f := newFixture(t)
		before := profile.State{UserID: player, Streak: score.Streak{Kills: 2, Score: 38, Groups: 1}}
		f.store.players[player] = cloneState(&before)
		id := f.issue(player)
		f.store.pending = []pendingRow{{userID: player, kind: KindProfile}}
		f.now = f.now.Add(25 * time.Hour)
		f.store.fail[method] = errBoom
		expired, cleared, err := f.Sweep(context.Background())
		if !errors.Is(err, errBoom) {
			t.Errorf("panne de %s : erreur %v", method, err)
		}
		// Seules les pannes de ClearCells et de PendingUsers laissent l'expiration se faire.
		wantExpired := int64(0)
		if method == "ClearCells" || method == "PendingUsers" {
			wantExpired = 1
		}
		if expired != wantExpired || (f.store.records[id].Status == StatusExpired) != (wantExpired == 1) ||
			reflect.DeepEqual(f.state(player), before) != (wantExpired == 0) {
			t.Errorf("panne de %s : %d expirée(s), rencontre %s, état %+v", method, expired, f.store.records[id].Status, f.state(player))
		}
		if (method == "ClearCells") != (cleared == 0) {
			t.Errorf("panne de %s : %d cellule(s) effacée(s)", method, cleared)
		}
		if (method == "PendingUsers") != (len(f.mirror.objects) == 0) {
			t.Errorf("panne de %s : copies %v, file %v", method, f.mirror.objects, f.store.pending)
		}
		// La passe suivante, sans panne, finit le travail.
		delete(f.store.fail, method)
		if _, _, err := f.Sweep(context.Background()); err != nil || f.store.records[id].Status != StatusExpired || f.state(player).Streak != (score.Streak{}) ||
			f.store.records[id].Cell != "" || len(f.store.pending) != 0 {
			t.Errorf("passe après une panne de %s : %v, rencontre %+v, état %+v", method, err, f.store.records[id], f.state(player))
		}
	}
}
