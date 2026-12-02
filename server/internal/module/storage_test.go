package module

import (
	"context"
	"errors"
	"fmt"
	"sync"
	"testing"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"
)

const userID = "0b0f7a3e-5a51-4c2b-9d0e-2f6f3c1a9e77"

// fakeNakama imite le stockage et les comptes.
type fakeNakama struct {
	mu       sync.Mutex
	objects  map[string]*runtime.StorageWrite
	writes   int
	user     *api.User
	account  *api.Account // s'il est posé, le compte entier rendu par AccountGetId
	failWith error
	// Classements (leaderboards_test.go) : ceux qui existent, les joueurs qui ont choisi
	// un pseudonyme, et la panne à rendre.
	boards     map[string]*fakeBoard
	named      []string
	failBoards error
}

func (f *fakeNakama) MatchCreate(context.Context, string, map[string]any) (string, error) {
	return "", errors.New("pas de match en test unitaire")
}

func (f *fakeNakama) MatchSignal(context.Context, string, string) (string, error) {
	return "", runtime.ErrMatchNotFound
}

func (f *fakeNakama) AccountGetId(context.Context, string) (*api.Account, error) { //nolint:revive // nom imposé par Nakama
	if f.account != nil {
		return f.account, f.failWith
	}
	return &api.Account{User: f.user}, f.failWith
}

func (f *fakeNakama) StorageRead(_ context.Context, reads []*runtime.StorageRead) ([]*api.StorageObject, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	var objects []*api.StorageObject
	for _, read := range reads {
		if w, found := f.objects[read.Collection+"/"+read.Key+"/"+read.UserID]; found {
			objects = append(objects, &api.StorageObject{Value: w.Value, Version: w.Version,
				PermissionRead: int32(w.PermissionRead), PermissionWrite: int32(w.PermissionWrite)}) //nolint:gosec // 0, 1 ou 2
		}
	}
	return objects, f.failWith
}

// StorageWrite suit les règles de Nakama : « * » exige l'absence de l'objet, toute autre
// version non vide doit être la version courante. La version stockée change à chaque écriture.
func (f *fakeNakama) StorageWrite(_ context.Context, writes []*runtime.StorageWrite) ([]*api.StorageObjectAck, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	for _, write := range writes {
		id := write.Collection + "/" + write.Key + "/" + write.UserID
		current, found := f.objects[id]
		if (write.Version == "*" && found) || (write.Version != "*" && write.Version != "" && (!found || current.Version != write.Version)) {
			return nil, runtime.ErrStorageRejectedVersion
		}
		f.writes++
		stored := *write
		stored.Version = fmt.Sprint("v", f.writes)
		f.objects[id] = &stored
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
	// L'objet est une copie : chaque écriture remplace la précédente, sans condition de
	// version, et le rend au serveur seul.
	for _, value := range []string{`{"xp":1}`, `{"xp":2}`} {
		if err := store.Write(ctx, userID, value); err != nil {
			t.Fatal(err)
		}
		object, found, err := store.Read(ctx, userID)
		if object.Value != value || !object.ServerOnly || !found || err != nil {
			t.Errorf("relecture : %+v, %v, %v", object, found, err)
		}
	}
	// Un objet posé avec les permissions d'un client est repris par le serveur.
	nk.objects["profile/profile/"+userID].PermissionRead = 2
	if err := store.Write(ctx, userID, `{"xp":3}`); err != nil || nk.objects["profile/profile/"+userID].PermissionRead != 0 || nk.objects["profile/profile/"+userID].Version == "*" {
		t.Errorf("écriture sur un objet lisible par tous : %v, %+v", err, nk.objects["profile/profile/"+userID])
	}
	// Un objet lisible ou modifiable par son propriétaire n'est pas réservé au serveur.
	for _, permissions := range [][2]int{{1, 0}, {0, 1}, {2, 1}} {
		nk.objects["profile/profile/"+userID].PermissionRead = permissions[0]
		nk.objects["profile/profile/"+userID].PermissionWrite = permissions[1]
		if object, _, _ := store.Read(ctx, userID); object.ServerOnly {
			t.Errorf("permissions %v : objet tenu pour réservé au serveur", permissions)
		}
	}
	if name, err := (accounts{nk}).DisplayName(ctx, userID); name != "généré" || err != nil {
		t.Errorf("sans pseudonyme : %q, %v ; attendu le nom d'utilisateur", name, err)
	}
	nk.failWith = errors.New("panne")
	if _, _, err := store.Read(ctx, userID); err == nil {
		t.Error("erreur de lecture avalée")
	}
	if err := store.Write(ctx, userID, `{}`); err == nil {
		t.Error("erreur d'écriture avalée")
	}
	if _, err := (accounts{nk}).DisplayName(ctx, userID); err == nil {
		t.Error("erreur de compte avalée")
	}
}

func TestStorageGuardsRejectServerOnlyCollections(t *testing.T) {
	reg := &fakeRegistrar{rpcs: map[string]RPCFunc{}}
	if err := registerStorageGuards(reg); err != nil || reg.beforeWrite == nil || reg.beforeDelete == nil {
		t.Fatalf("hooks non enregistrés : %v", err)
	}
	ctx := context.Background()
	denied := func(err error) bool {
		var nakamaErr *runtime.Error
		return errors.As(err, &nakamaErr) && nakamaErr.Code == 7
	}
	free := &api.WriteStorageObject{Collection: "notes", Key: "a", Value: "{}"}
	forged := &api.WriteStorageObject{Collection: "profile", Key: "profile", Value: `{"xp":130500}`}
	other := &api.WriteStorageObject{Collection: "profile", Key: "autre", Value: "{}"}
	for _, objects := range [][]*api.WriteStorageObject{{forged}, {other}, {free, forged}} {
		in := &api.WriteStorageObjectsRequest{Objects: objects}
		if out, err := reg.beforeWrite(ctx, nil, nil, nil, in); out != nil || !denied(err) {
			t.Errorf("écriture %v acceptée : %v, %v", objects, out, err)
		}
	}
	allowed := &api.WriteStorageObjectsRequest{Objects: []*api.WriteStorageObject{free}}
	if out, err := reg.beforeWrite(ctx, nil, nil, nil, allowed); out != allowed || err != nil {
		t.Errorf("écriture hors collection réservée refusée : %v", err)
	}
	remove := &api.DeleteStorageObjectsRequest{ObjectIds: []*api.DeleteStorageObjectId{
		{Collection: "notes", Key: "a"}, {Collection: "profile", Key: "profile"}}}
	if out, err := reg.beforeDelete(ctx, nil, nil, nil, remove); out != nil || !denied(err) {
		t.Errorf("suppression du profil acceptée : %v, %v", out, err)
	}
	keep := &api.DeleteStorageObjectsRequest{ObjectIds: []*api.DeleteStorageObjectId{{Collection: "notes", Key: "a"}}}
	if out, err := reg.beforeDelete(ctx, nil, nil, nil, keep); out != keep || err != nil {
		t.Errorf("suppression hors collection réservée refusée : %v", err)
	}
	if !serverOnlyCollections[profileCollection] {
		t.Error("la collection du profil doit être réservée au serveur")
	}
}
