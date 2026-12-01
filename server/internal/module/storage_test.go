package module

import (
	"context"
	"errors"
	"sync"
	"testing"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/profile"
)

const userID = "0b0f7a3e-5a51-4c2b-9d0e-2f6f3c1a9e77"

// fakeNakama imite le stockage (écriture « si absent » par la version « * ») et les comptes.
type fakeNakama struct {
	mu       sync.Mutex
	objects  map[string]*runtime.StorageWrite
	user     *api.User
	failWith error
}

func (f *fakeNakama) AccountGetId(context.Context, string) (*api.Account, error) { //nolint:revive // nom imposé par Nakama
	return &api.Account{User: f.user}, f.failWith
}

func (f *fakeNakama) StorageRead(_ context.Context, reads []*runtime.StorageRead) ([]*api.StorageObject, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	var objects []*api.StorageObject
	for _, read := range reads {
		if w, found := f.objects[read.Collection+"/"+read.Key+"/"+read.UserID]; found {
			objects = append(objects, &api.StorageObject{Value: w.Value})
		}
	}
	return objects, f.failWith
}

func (f *fakeNakama) StorageWrite(_ context.Context, writes []*runtime.StorageWrite) ([]*api.StorageObjectAck, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	for _, write := range writes {
		id := write.Collection + "/" + write.Key + "/" + write.UserID
		if _, found := f.objects[id]; found && write.Version == "*" {
			return nil, runtime.ErrStorageRejectedVersion
		}
		f.objects[id] = write
	}
	return nil, f.failWith
}

func TestProfileStoreAndAccounts(t *testing.T) {
	ctx := context.Background()
	nk := &fakeNakama{objects: map[string]*runtime.StorageWrite{}, user: &api.User{Username: "généré"}}
	store := profileStore{nk}
	if _, found, err := store.Read(ctx, userID); found || err != nil {
		t.Errorf("lecture d'un profil absent : %v, %v", found, err)
	}
	if err := store.Create(ctx, userID, `{"xp":1}`); err != nil {
		t.Fatal(err)
	}
	if err := store.Create(ctx, userID, `{"xp":2}`); !errors.Is(err, profile.ErrExists) {
		t.Errorf("seconde création : %v, attendu ErrExists", err)
	}
	if value, found, err := store.Read(ctx, userID); value != `{"xp":1}` || !found || err != nil {
		t.Errorf("relecture : %q, %v, %v", value, found, err)
	}
	if name, err := (accounts{nk}).DisplayName(ctx, userID); name != "généré" || err != nil {
		t.Errorf("sans pseudonyme : %q, %v ; attendu le nom d'utilisateur", name, err)
	}
	nk.failWith = errors.New("panne")
	if _, _, err := store.Read(ctx, userID); err == nil {
		t.Error("erreur de lecture avalée")
	}
	if _, err := (accounts{nk}).DisplayName(ctx, userID); err == nil {
		t.Error("erreur de compte avalée")
	}
}
