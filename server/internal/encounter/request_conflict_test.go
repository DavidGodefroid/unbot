package encounter

import (
	"context"
	"fmt"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// conflictingStore reproduit la violation de l'index unique encounters_one_issued_per_user :
// les conflicts premières insertions échouent comme si une autre transaction venait de
// valider une rencontre « issued » du même joueur, hors de l'ordre des verrous. Cette
// rencontre (planted) est visible dès la transaction suivante. owners note le propriétaire
// demandé à chaque lecture verrouillée d'une rencontre.
type conflictingStore struct {
	*memoryStore
	conflicts int
	planted   *Record
	inserts   int
	owners    []string
}

func (c *conflictingStore) Tx(ctx context.Context, fn func(tx Tx) error) error {
	conflicted := false
	err := c.memoryStore.Tx(ctx, func(tx Tx) error { return fn(conflictingTx{tx, c, &conflicted}) })
	if conflicted && c.planted != nil {
		c.mu.Lock()
		record := *c.planted
		c.records[record.ID] = &record
		c.mu.Unlock()
	}
	return err
}

type conflictingTx struct {
	Tx
	c          *conflictingStore
	conflicted *bool
}

func (t conflictingTx) Insert(record Record) error {
	t.c.inserts++
	if t.c.inserts <= t.c.conflicts {
		*t.conflicted = true
		return fmt.Errorf("%w : duplicate key value violates unique constraint", ErrOpenEncounter)
	}
	return t.Tx.Insert(record)
}

func (t conflictingTx) Encounter(id, ownerID string) (Record, bool, error) {
	t.c.owners = append(t.c.owners, ownerID)
	return t.Tx.Encounter(id, ownerID)
}

// L'index unique refuse l'insertion : la demande repart du début, relit la rencontre
// apparue entre-temps et la redélivre. Ce n'est pas une panne, et rien n'est créé en double.
func TestUniqueIndexViolationRedeliversTheOpenEncounter(t *testing.T) {
	f := newFixture(t)
	planted := &Record{
		ID: "9f1c2d3e-4b5a-4c6d-8e7f-001122334455", UserID: player, Seed: 77, Wave: 1, Status: StatusIssued,
		IssuedAt: f.now, ExpiresAt: f.now.Add(time.Hour),
		Composition: Composition{Robots: []spawn.Robot{{RobotID: 1, Type: "SCOUT"}}, Pickups: []spawn.Pickup{}},
	}
	store := &conflictingStore{memoryStore: f.store, conflicts: 1, planted: planted}
	f.Store = store
	out, err := f.call(t, f.HandleRequestEncounter, player, smallRoom)
	if err != nil || code(out) != "" || out["encounter_id"] != planted.ID || show(out["seed"], out["wave"]) != "77 1" {
		t.Fatalf("demande après une violation de l'index unique : %v, %v ; attendu la rencontre %s redélivrée", out, err, planted.ID)
	}
	if len(f.store.records) != 1 || store.inserts != 1 {
		t.Errorf("%d rencontre(s) en base après %d insertion(s), attendu la seule rencontre apparue", len(f.store.records), store.inserts)
	}
	// Elle se termine comme une autre.
	f.now = f.now.Add(2 * time.Second)
	done, err := f.call(t, f.HandleCompleteEncounter, player, `{"encounter_id":"`+planted.ID+`","duration_ms":0,"shots_fired":1,"kills":[{"robot_id":1,"weapon":"PISTOL","weak_point":true,"at_ms":0}]}`)
	if err != nil || show(done["points"]) != "10" {
		t.Errorf("complétion de la rencontre redélivrée : %v, %v", done, err)
	}
	// La violation se répète à chaque reprise (la rencontre apparue est réglée chaque fois
	// avant la relecture) : la demande renonce après requestAttempts essais, sans rien écrire.
	g := newFixture(t)
	stubborn := &conflictingStore{memoryStore: g.store, conflicts: requestAttempts}
	g.Store = stubborn
	if _, err := g.call(t, g.HandleRequestEncounter, player, smallRoom); err == nil || stubborn.inserts != requestAttempts || len(g.store.records) != 0 {
		t.Errorf("violation à chaque reprise : %v après %d insertion(s), %d rencontre(s)", err, stubborn.inserts, len(g.store.records))
	}
}

// Le propriétaire est contrôlé avant le verrou : la complétion ne lit, donc ne verrouille,
// que la rencontre de son joueur. Celle d'un autre lui est « inconnue ». La tâche de
// rétention, elle, lit les rencontres de tous.
func TestCompletionNeverLocksAnotherPlayersEncounter(t *testing.T) {
	f := newFixture(t)
	store := &conflictingStore{memoryStore: f.store}
	f.Store = store
	theirs := f.issue(otherUser)
	out := f.complete(t, player, summaryJSON(theirs, ""))
	if code(out) != "NOT_FOUND" || len(store.owners) != 1 || store.owners[0] != player {
		t.Fatalf("complétion de la rencontre d'un autre : %v, propriétaire demandé %q", out, store.owners)
	}
	err := f.store.Tx(context.Background(), func(tx Tx) error {
		if _, found, err := tx.Encounter(theirs, player); found || err != nil {
			t.Errorf("rencontre d'un autre rendue au joueur : %v, %v", found, err)
		}
		if record, found, err := tx.Encounter(theirs, otherUser); !found || err != nil || record.UserID != otherUser {
			t.Errorf("rencontre refusée à son joueur : %v, %v", found, err)
		}
		return nil
	})
	if err != nil {
		t.Fatal(err)
	}
	if f.store.records[theirs].Status != StatusIssued || f.state(otherUser).XP != 0 {
		t.Errorf("rencontre de l'autre joueur après la tentative : %+v", f.store.records[theirs])
	}
	f.now = f.now.Add(2 * time.Hour)
	if expired, _, err := f.Sweep(context.Background()); err != nil || expired != 1 || store.owners[len(store.owners)-1] != "" {
		t.Errorf("rétention : %d expirée(s), %v, propriétaire demandé %q", expired, err, store.owners)
	}
}
