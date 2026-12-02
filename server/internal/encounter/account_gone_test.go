package encounter

import (
	"context"
	"errors"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// Compte supprimé dont Nakama accepte encore la session : chaque RPC qui écrirait rend
// UNAUTHENTICATED, et rien n'est écrit, ni état, ni rencontre, ni projection, ni copie.
func TestDeletedAccountWritesNothing(t *testing.T) {
	f := newFixture(t)
	f.played(t, player)
	id := f.issue(otherUser) // la rencontre d'un autre joueur n'y change rien
	f.store.gone[player] = true
	// Après le nettoyage de la suppression : plus rien du joueur.
	if _, err := f.Purge(context.Background(), player); err != nil || f.rowsOf(player) != nothingLeft {
		t.Fatalf("nettoyage : %v, reste %s", err, f.rowsOf(player))
	}
	copies, writes := len(f.mirror.objects), f.boards.writes
	for name, call := range map[string]func() (map[string]any, error){
		"demande":                   func() (map[string]any, error) { return f.call(t, f.HandleRequestEncounter, player, smallRoom) },
		"demande avec fin de série": func() (map[string]any, error) { return f.call(t, f.HandleRequestEncounter, player, streakEndedRoom) },
		"complétion":                func() (map[string]any, error) { return f.call(t, f.HandleCompleteEncounter, player, f.fight(id)) },
		"export":                    func() (map[string]any, error) { return f.call(t, f.HandleExportData, player, `{}`) },
	} {
		if out, err := call(); err != nil || code(out) != "UNAUTHENTICATED" {
			t.Errorf("%s pour un compte supprimé : %v, %v ; attendu UNAUTHENTICATED", name, out, err)
		}
	}
	state, err := f.LoadState(context.Background(), player)
	var refusal *rpc.Error
	if state != nil || !errors.As(err, &refusal) || refusal.Code != rpc.Unauthenticated {
		t.Errorf("état d'un compte supprimé : %+v, %v ; attendu UNAUTHENTICATED", state, err)
	}
	if f.rowsOf(player) != nothingLeft || len(f.mirror.objects) != copies || f.boards.writes != writes {
		t.Errorf("écritures pour un compte supprimé : %s, %d copie(s), %d écriture(s) de classement",
			f.rowsOf(player), len(f.mirror.objects)-copies, f.boards.writes-writes)
	}
	// La rencontre de l'autre joueur est intacte.
	if record := f.store.records[id]; record.Status != StatusIssued {
		t.Errorf("rencontre de l'autre joueur : %+v", record)
	}
	// Lecture du compte en panne : panne interne, rien d'écrit.
	f.store.fail["Account"] = errBoom
	for name, handler := range map[string]rpc.Handler{"demande": f.HandleRequestEncounter, "complétion": f.HandleCompleteEncounter} {
		payload := smallRoom
		if name == "complétion" {
			payload = f.fight(id)
		}
		if _, err := f.call(t, handler, otherUser, payload); !errors.Is(err, errBoom) {
			t.Errorf("%s, lecture du compte en panne : %v", name, err)
		}
	}
	if _, err := f.LoadState(context.Background(), otherUser); !errors.Is(err, errBoom) {
		t.Errorf("état, lecture du compte en panne : %v", err)
	}
	if exists, err := f.store.AccountExists(context.Background(), player); exists || err != nil {
		t.Errorf("AccountExists d'un compte supprimé : %v, %v", exists, err)
	}
}

// Rétention : la rencontre échue d'un compte supprimé n'est pas touchée (le nettoyage des
// joueurs sans compte l'efface), et aucun état n'est recréé pour lui.
func TestExpireLeavesADeletedAccountAlone(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	f.store.mu.Lock()
	delete(f.store.players, player)
	f.store.mu.Unlock()
	f.store.gone[player] = true
	f.now = f.now.Add(2 * time.Hour)
	if expired, _, err := f.Sweep(context.Background()); err != nil || expired != 0 || f.store.records[id].Status != StatusIssued {
		t.Errorf("passe de rétention : %d expirée(s), %v, rencontre %+v", expired, err, f.store.records[id])
	}
	if _, found := f.store.players[player]; found || len(f.store.pending) != 0 {
		t.Errorf("état recréé %v, file %v", found, f.store.pending)
	}
	// Le nettoyage la retire ensuite.
	if purged, err := f.PurgeOrphans(context.Background()); err != nil || purged != 1 || f.rowsOf(player) != nothingLeft {
		t.Errorf("nettoyage : %d, %v, reste %s", purged, err, f.rowsOf(player))
	}
}
