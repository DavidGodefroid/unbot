// Package module branche les services d'Unbot sur le runtime Go de Nakama. C'est la seule
// couche qui connaît nakama-common ; elle reste mince et ne porte aucune règle de jeu.
package module

import (
	"context"
	"database/sql"
	"errors"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/profile"
)

// Nakama est la partie de runtime.NakamaModule dont le module a besoin.
type Nakama interface {
	AccountGetId(ctx context.Context, userID string) (*api.Account, error)
	StorageRead(ctx context.Context, reads []*runtime.StorageRead) ([]*api.StorageObject, error)
	StorageWrite(ctx context.Context, writes []*runtime.StorageWrite) ([]*api.StorageObjectAck, error)
	UsersGetId(ctx context.Context, userIDs, facebookIDs []string) ([]*api.User, error)
	LeaderboardCreate(ctx context.Context, id string, authoritative bool, sortOrder, operator, resetSchedule string, metadata map[string]any, enableRanks bool) error
	LeaderboardRecordWrite(ctx context.Context, id, ownerID, username string, score, subscore int64, metadata map[string]any, overrideOperator *int) (*api.LeaderboardRecord, error)
	LeaderboardRecordDelete(ctx context.Context, id, ownerID string) error
	LeaderboardRecordsList(ctx context.Context, id string, ownerIDs []string, limit int, cursor string, expiry int64) (records, ownerRecords []*api.LeaderboardRecord, nextCursor, prevCursor string, err error)
}

// Emplacement du profil dans le stockage Nakama : un objet par joueur.
const (
	profileCollection = "profile"
	profileKey        = "profile"
)

// serverOnlyCollections liste les collections de stockage réservées au serveur. Toute
// collection que le module écrit pour faire foi (profil, plus tard d'autres) doit y
// figurer : les hooks ci-dessous refusent aux clients d'y écrire ou d'y supprimer quoi
// que ce soit, y compris un objet qui n'existe pas encore.
var serverOnlyCollections = map[string]bool{
	profileCollection: true,
}

// codePermissionDenied est le code gRPC « PermissionDenied » (HTTP 403).
const codePermissionDenied = 7

// StorageHooks est la partie de runtime.Initializer qui filtre les écritures de stockage
// des clients. Les appels du module lui-même (nk.StorageWrite) ne passent pas par là.
type StorageHooks interface {
	RegisterBeforeWriteStorageObjects(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, in *api.WriteStorageObjectsRequest) (*api.WriteStorageObjectsRequest, error)) error
	RegisterBeforeDeleteStorageObjects(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, in *api.DeleteStorageObjectsRequest) (*api.DeleteStorageObjectsRequest, error)) error
}

// registerStorageGuards refuse aux clients l'écriture et la suppression d'objets dans les
// collections réservées au serveur. Une requête qui en vise une est refusée en entier.
func registerStorageGuards(hooks StorageHooks) error {
	err := hooks.RegisterBeforeWriteStorageObjects(func(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, in *api.WriteStorageObjectsRequest) (*api.WriteStorageObjectsRequest, error) {
		for _, object := range in.GetObjects() {
			if err := guardCollection(object.GetCollection()); err != nil {
				return nil, err
			}
		}
		return in, nil
	})
	if err != nil {
		return err
	}
	return hooks.RegisterBeforeDeleteStorageObjects(func(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, in *api.DeleteStorageObjectsRequest) (*api.DeleteStorageObjectsRequest, error) {
		for _, id := range in.GetObjectIds() {
			if err := guardCollection(id.GetCollection()); err != nil {
				return nil, err
			}
		}
		return in, nil
	})
}

func guardCollection(collection string) error {
	if serverOnlyCollections[collection] {
		return runtime.NewError("collection réservée au serveur : "+collection, codePermissionDenied)
	}
	return nil
}

// profileStore range les profils dans le stockage Nakama. Les objets ne sont ni lisibles
// ni modifiables par les clients : seul le module y accède.
type profileStore struct{ nk Nakama }

func (s profileStore) Read(ctx context.Context, userID string) (profile.Object, bool, error) {
	objects, err := s.nk.StorageRead(ctx, []*runtime.StorageRead{
		{Collection: profileCollection, Key: profileKey, UserID: userID},
	})
	if err != nil || len(objects) == 0 {
		return profile.Object{}, false, err
	}
	object := objects[0]
	return profile.Object{
		Value: object.GetValue(), Version: object.GetVersion(),
		ServerOnly: object.GetPermissionRead() == runtime.STORAGE_PERMISSION_NO_READ &&
			object.GetPermissionWrite() == runtime.STORAGE_PERMISSION_NO_WRITE,
	}, true, nil
}

func (s profileStore) Write(ctx context.Context, userID, value, ifVersion string) error {
	if ifVersion == "" {
		ifVersion = "*" // version « * » : l'écriture n'aboutit que si l'objet n'existe pas
	}
	_, err := s.nk.StorageWrite(ctx, []*runtime.StorageWrite{{
		Collection: profileCollection, Key: profileKey, UserID: userID, Value: value, Version: ifVersion,
		PermissionRead:  runtime.STORAGE_PERMISSION_NO_READ,
		PermissionWrite: runtime.STORAGE_PERMISSION_NO_WRITE,
	}})
	if errors.Is(err, runtime.ErrStorageRejectedVersion) {
		return profile.ErrConflict
	}
	return err
}

// accounts lit le pseudonyme dans le compte Nakama. Tant que le joueur n'en a pas choisi,
// c'est le nom d'utilisateur généré par Nakama à la création du compte.
type accounts struct{ nk Nakama }

func (a accounts) DisplayName(ctx context.Context, userID string) (string, error) {
	account, err := a.nk.AccountGetId(ctx, userID)
	if err != nil {
		return "", err
	}
	if name := account.GetUser().GetDisplayName(); name != "" {
		return name, nil
	}
	return account.GetUser().GetUsername(), nil
}
