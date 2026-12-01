// Package module branche les services d'Unbot sur le runtime Go de Nakama. C'est la seule
// couche qui connaît nakama-common ; elle reste mince et ne porte aucune règle de jeu.
package module

import (
	"context"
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
}

// Emplacement du profil dans le stockage Nakama : un objet par joueur.
const (
	profileCollection = "profile"
	profileKey        = "profile"
)

// profileStore range les profils dans le stockage Nakama. Les objets ne sont ni lisibles
// ni modifiables par les clients : seul le module y accède.
type profileStore struct{ nk Nakama }

func (s profileStore) Read(ctx context.Context, userID string) (string, bool, error) {
	objects, err := s.nk.StorageRead(ctx, []*runtime.StorageRead{
		{Collection: profileCollection, Key: profileKey, UserID: userID},
	})
	if err != nil || len(objects) == 0 {
		return "", false, err
	}
	return objects[0].GetValue(), true, nil
}

func (s profileStore) Create(ctx context.Context, userID, value string) error {
	// Version « * » : l'écriture n'aboutit que si l'objet n'existe pas encore.
	_, err := s.nk.StorageWrite(ctx, []*runtime.StorageWrite{{
		Collection: profileCollection, Key: profileKey, UserID: userID, Value: value, Version: "*",
		PermissionRead:  runtime.STORAGE_PERMISSION_NO_READ,
		PermissionWrite: runtime.STORAGE_PERMISSION_NO_WRITE,
	}})
	if errors.Is(err, runtime.ErrStorageRejectedVersion) {
		return profile.ErrExists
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
