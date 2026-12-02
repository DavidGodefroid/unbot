// Package module branche les services d'Unbot sur le runtime Go de Nakama. C'est la seule
// couche qui connaît nakama-common ; elle reste mince et ne porte aucune règle de jeu.
package module

import (
	"context"
	"database/sql"
	"time"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/encounter"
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
	MatchCreate(ctx context.Context, module string, params map[string]any) (string, error)
	MatchSignal(ctx context.Context, id string, data string) (string, error)
	LeaderboardRecordsList(ctx context.Context, id string, ownerIDs []string, limit int, cursor string, expiry int64) (records, ownerRecords []*api.LeaderboardRecord, nextCursor, prevCursor string, err error)
}

// Emplacement du profil dans le stockage Nakama : un objet par joueur.
const (
	profileCollection = "profile"
	profileKey        = "profile"
)

// serverOnlyCollections liste les collections de stockage réservées au serveur. Toute
// collection que le module est seul à écrire (profil, plus tard d'autres) doit y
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

// profileStore range la copie des profils dans le stockage Nakama. Les objets ne sont ni
// lisibles ni modifiables par les clients : seul le module y accède.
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
		Value: object.GetValue(),
		ServerOnly: object.GetPermissionRead() == runtime.STORAGE_PERMISSION_NO_READ &&
			object.GetPermissionWrite() == runtime.STORAGE_PERMISSION_NO_WRITE,
	}, true, nil
}

// Write remplace l'objet, sans condition de version : c'est une copie de player_state,
// et une écriture dépassée est corrigée par la relecture qui la suit (encounter.Service.Project).
func (s profileStore) Write(ctx context.Context, userID, value string) error {
	_, err := s.nk.StorageWrite(ctx, []*runtime.StorageWrite{{
		Collection: profileCollection, Key: profileKey, UserID: userID, Value: value,
		PermissionRead:  runtime.STORAGE_PERMISSION_NO_READ,
		PermissionWrite: runtime.STORAGE_PERMISSION_NO_WRITE,
	}})
	return err
}

// accounts lit les comptes Nakama.
type accounts struct{ nk Nakama }

// DisplayName rend le pseudonyme. Tant que le joueur n'en a pas choisi, c'est le nom
// d'utilisateur généré par Nakama à la création du compte.
func (a accounts) DisplayName(ctx context.Context, userID string) (string, error) {
	account, err := a.nk.AccountGetId(ctx, userID)
	if err != nil {
		return "", err
	}
	return displayName(account.GetUser()), nil
}

func displayName(user *api.User) string {
	if name := user.GetDisplayName(); name != "" {
		return name
	}
	return user.GetUsername()
}

// Account implémente encounter.Accounts : ce que l'export des données dit du compte, au
// joueur lui-même (issue #273) : noms, dates, moyens de connexion et leurs identifiants
// (appareils, comptes Apple et Google).
func (a accounts) Account(ctx context.Context, userID string) (encounter.Account, error) {
	account, err := a.nk.AccountGetId(ctx, userID)
	if err != nil {
		return encounter.Account{}, err
	}
	user := account.GetUser()
	out := encounter.Account{
		Username: user.GetUsername(), DisplayName: displayName(user), Linked: []string{}, DeviceIDs: []string{},
		AppleID: user.GetAppleId(), GoogleID: user.GetGoogleId(),
	}
	if created := user.GetCreateTime(); created != nil {
		out.CreatedAt = created.AsTime()
	}
	if updated := user.GetUpdateTime(); updated != nil {
		out.UpdatedAt = updated.AsTime()
	}
	for _, device := range account.GetDevices() {
		out.DeviceIDs = append(out.DeviceIDs, device.GetId())
	}
	if len(account.GetDevices()) > 0 {
		out.Linked = append(out.Linked, "device")
	}
	if user.GetAppleId() != "" {
		out.Linked = append(out.Linked, "apple")
	}
	if user.GetGoogleId() != "" {
		out.Linked = append(out.Linked, "google")
	}
	return out, nil
}

// AccountHooks est la partie de runtime.Initializer qui suit la suppression d'un compte
// par l'API client de Nakama (DELETE /v2/account).
type AccountHooks interface {
	RegisterAfterDeleteAccount(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule) error) error
}

// Purger efface ce que le jeu garde d'un joueur (encounter.Service.Purge).
type Purger interface {
	Purge(ctx context.Context, userID string) (int64, error)
}

// purgeTimeout borne le nettoyage qui suit la suppression d'un compte. Le hook tourne
// dans la requête DELETE /v2/account : Nakama ne rend pas une réponse qui arrive après dix
// secondes (socket.write_timeout_ms, voir itest.TestNakamaDropsAnAnswerLaterThanTenSeconds).
// Comme encounter.settleTimeout, il garde trois secondes de marge ; un nettoyage coupé est
// repris par la tâche des joueurs sans compte.
const purgeTimeout = 7 * time.Second

// registerAccountCleanup efface les données de jeu d'un joueur dès que Nakama a supprimé
// son compte (docs/rpc.md, « Suppression du compte »). Nakama a alors déjà effacé le
// compte, ses objets de stockage et ses lignes de classement ; le hook ne suit pas la
// connexion du client. S'il échoue, le compte est supprimé quand même : la tâche de
// nettoyage des joueurs sans compte reprend ce qui reste.
func registerAccountCleanup(hooks AccountHooks, purger Purger) error {
	return hooks.RegisterAfterDeleteAccount(func(ctx context.Context, logger runtime.Logger, _ *sql.DB, _ runtime.NakamaModule) error {
		userID, _ := ctx.Value(runtime.RUNTIME_CTX_USER_ID).(string)
		if userID == "" {
			return nil
		}
		ctx, cancel := context.WithTimeout(context.WithoutCancel(ctx), purgeTimeout)
		defer cancel()
		rows, err := purger.Purge(ctx, userID)
		if err != nil {
			logger.Error("compte supprimé, données de jeu à reprendre par le nettoyage : %v", err)
			return nil
		}
		logger.Info("compte supprimé : %d ligne(s) de données de jeu effacée(s)", rows)
		return nil
	})
}
