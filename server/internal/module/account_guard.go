package module

import (
	"context"
	"database/sql"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"
	"google.golang.org/protobuf/types/known/wrapperspb"

	"github.com/davidgodefroid/unbot/server/internal/pseudonym"
)

// codeInvalidArgument est le code gRPC « InvalidArgument » (HTTP 400).
const codeInvalidArgument = 3

// errReadOnlyField est le message d'un changement refusé d'un champ du compte que le
// joueur ne choisit pas.
const errReadOnlyField = "ACCOUNT_FIELD_READ_ONLY"

// AccountGuardHooks est la partie de runtime.Initializer qui filtre ce qu'un client écrit
// dans son compte Nakama.
type AccountGuardHooks interface {
	RegisterBeforeUpdateAccount(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, in *api.UpdateAccountRequest) (*api.UpdateAccountRequest, error)) error
	RegisterBeforeAuthenticateDevice(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, in *api.AuthenticateDeviceRequest) (*api.AuthenticateDeviceRequest, error)) error
}

// registerAccountGuards filtre ce qu'un joueur peut mettre dans son compte (docs/spec.md,
// section 6, « Comptes » ; section 7, « Vie privée ») :
//
//   - PUT /v2/account ne change que le pseudonyme (display_name), filtré par
//     pseudonym.Check et enregistré normalisé. Le nom d'utilisateur, la photo, la langue,
//     le lieu et le fuseau horaire ne sont pas des données du jeu : une valeur non vide
//     est refusée en entier (ACCOUNT_FIELD_READ_ONLY). Un champ envoyé vide est ignoré
//     (docs/rpc.md) : Nakama écrirait lang_tag = NULL, refusé par la base (HTTP 500).
//     Sans aucun champ à écrire, le pseudonyme actuel est réécrit à l'identique : Nakama
//     refuse une mise à jour vide ;
//   - à la création d'un compte par identifiant d'appareil, le nom d'utilisateur demandé
//     est ignoré : Nakama en tire un au hasard. Ce nom s'affiche aux classements tant
//     qu'il n'y a pas de pseudonyme, il ne doit donc pas échapper au filtre.
//
// Un refus est une erreur InvalidArgument (HTTP 400) dont le message est le code de la
// raison : PSEUDONYM_LENGTH, PSEUDONYM_CHARACTERS, PSEUDONYM_FORBIDDEN ou
// ACCOUNT_FIELD_READ_ONLY.
func registerAccountGuards(hooks AccountGuardHooks, names displayNames) error {
	err := hooks.RegisterBeforeUpdateAccount(func(ctx context.Context, logger runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, in *api.UpdateAccountRequest) (*api.UpdateAccountRequest, error) {
		return guardAccountUpdate(in, func() (string, error) {
			name, err := names.DisplayName(ctx, userOf(ctx))
			if err != nil {
				logger.Error("mise à jour du compte : pseudonyme actuel illisible : %v", err)
			}
			return name, err
		})
	})
	if err != nil {
		return err
	}
	return hooks.RegisterBeforeAuthenticateDevice(func(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, in *api.AuthenticateDeviceRequest) (*api.AuthenticateDeviceRequest, error) {
		in.Username = ""
		return in, nil
	})
}

// displayNames lit le pseudonyme actuel d'un joueur (accounts).
type displayNames interface {
	DisplayName(ctx context.Context, userID string) (string, error)
}

func guardAccountUpdate(in *api.UpdateAccountRequest, current func() (string, error)) (*api.UpdateAccountRequest, error) {
	for _, field := range []*wrapperspb.StringValue{in.GetUsername(), in.GetAvatarUrl(), in.GetLangTag(), in.GetLocation(), in.GetTimezone()} {
		if field.GetValue() != "" {
			return nil, runtime.NewError(errReadOnlyField, codeInvalidArgument)
		}
	}
	in.Username, in.AvatarUrl, in.LangTag, in.Location, in.Timezone = nil, nil, nil, nil, nil
	if in.GetDisplayName() != nil {
		name, err := pseudonym.Check(in.GetDisplayName().GetValue())
		if err != nil {
			return nil, runtime.NewError(err.Error(), codeInvalidArgument)
		}
		if name != "" {
			in.DisplayName = wrapperspb.String(name)
			return in, nil
		}
	}
	name, err := current()
	if err != nil {
		return nil, runtime.NewError("internal error", codeInternal)
	}
	in.DisplayName = wrapperspb.String(name)
	return in, nil
}
