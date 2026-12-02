package module

import (
	"context"
	"database/sql"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"
	"google.golang.org/protobuf/types/known/wrapperspb"
)

// Execer écrit dans la base de Nakama (*sql.DB).
type Execer interface {
	ExecContext(ctx context.Context, query string, args ...any) (sql.Result, error)
}

// ProviderHooks est la partie de runtime.Initializer qui encadre les connexions et
// liaisons Apple et Google, et la création d'un compte par identifiant d'appareil.
type ProviderHooks interface {
	RegisterBeforeAuthenticateApple(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, in *api.AuthenticateAppleRequest) (*api.AuthenticateAppleRequest, error)) error
	RegisterBeforeAuthenticateGoogle(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, in *api.AuthenticateGoogleRequest) (*api.AuthenticateGoogleRequest, error)) error
	RegisterBeforeLinkApple(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, in *api.LinkAppleRequest) (*api.LinkAppleRequest, error)) error
	RegisterBeforeLinkGoogle(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, in *api.LinkGoogleRequest) (*api.LinkGoogleRequest, error)) error
	RegisterAfterAuthenticateGoogle(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, out *api.Session, in *api.AuthenticateGoogleRequest) error) error
	RegisterAfterLinkGoogle(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, in *api.LinkGoogleRequest) error) error
	RegisterAfterAuthenticateDevice(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, out *api.Session, in *api.AuthenticateDeviceRequest) error) error
}

// Écritures dans la table users de Nakama 3.42.0. Le pseudonyme n'est jamais vide : sans
// choix du joueur il vaut le nom d'utilisateur généré, et Nakama ne recopie le nom du
// compte Google que dans un pseudonyme vide (server/core_link.go, LinkGoogle ;
// server/core_authenticate.go, AuthenticateGoogle). La photo n'est jamais une donnée du
// jeu : un client ne peut pas en poser (registerAccountGuards), toute photo vient d'un
// fournisseur et est effacée.
const (
	// fillDisplayName donne au compte sans pseudonyme son nom d'utilisateur.
	fillDisplayName = `UPDATE users SET display_name = username WHERE id = $1::uuid AND COALESCE(display_name, '') = ''`
	// dropProviderProfile efface la photo et, pour un compte qui vient d'être créé par
	// Google, le nom recopié du compte Google.
	dropProviderProfile = `UPDATE users SET avatar_url = NULL, email = NULL,
		display_name = CASE WHEN $2 OR COALESCE(display_name, '') = '' THEN username ELSE display_name END
		WHERE id = $1::uuid AND (avatar_url IS NOT NULL OR $2 OR COALESCE(display_name, '') = '')`
)

// scrubAccountsQuery est la passe sur les comptes existants (ADR 0013, point 6), écrits
// avant ces hooks ou à côté d'eux : adresse et photo effacées, pseudonyme vide remplacé
// par le nom d'utilisateur. L'utilisateur système de Nakama n'est pas touché. Idempotente :
// une seconde passe ne trouve rien.
const scrubAccountsQuery = `UPDATE users SET avatar_url = NULL, email = NULL,
		display_name = CASE WHEN COALESCE(display_name, '') = '' THEN username ELSE display_name END
	WHERE id <> '00000000-0000-0000-0000-000000000000'
		AND (avatar_url IS NOT NULL OR email IS NOT NULL OR COALESCE(display_name, '') = '')`

// scrubAccounts lance la passe sur les comptes existants et rend le nombre de comptes
// nettoyés.
func scrubAccounts(ctx context.Context, db Execer) (int64, error) {
	result, err := db.ExecContext(ctx, scrubAccountsQuery)
	if err != nil {
		return 0, err
	}
	return result.RowsAffected()
}

// registerProviderGuards applique la section 7 (« Données stockées côté serveur :
// identifiant d'appareil, pseudonyme, progression, scores. Rien d'autre ») aux comptes
// Apple et Google :
//
//   - les quatre appels Apple et Google passent ImportEmail à faux, quoi qu'envoie le
//     client : Nakama n'enregistre pas l'adresse électronique (server/api_link.go, et
//     server/api_authenticate.go : absent, le paramètre vaut vrai) ; les connexions
//     ignorent aussi le nom d'utilisateur demandé, comme celle par appareil ;
//   - avant une liaison Google, un pseudonyme vide reçoit le nom d'utilisateur : Nakama ne
//     recopie alors pas le nom du compte Google. Après, la photo recopiée est effacée ;
//   - après une connexion Google, la photo est effacée et, si le compte vient d'être créé
//     (Nakama y a écrit le nom et la photo Google), le pseudonyme devient le nom
//     d'utilisateur ;
//   - après la création d'un compte par appareil, le pseudonyme reçoit le nom
//     d'utilisateur : aucun compte n'a de pseudonyme vide.
//
// Le nom et la photo Google restent en base entre l'écriture de Nakama et le hook
// d'après, quelques millisecondes ; si ce hook échoue (base injoignable), ils restent :
// l'erreur est journalisée, sans identifiant.
func registerProviderGuards(hooks ProviderHooks, db Execer) error {
	no := wrapperspb.Bool(false)
	steps := []func() error{
		func() error {
			return hooks.RegisterBeforeAuthenticateApple(func(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, in *api.AuthenticateAppleRequest) (*api.AuthenticateAppleRequest, error) {
				in.ImportEmail, in.Username = no, ""
				return in, nil
			})
		},
		func() error {
			return hooks.RegisterBeforeAuthenticateGoogle(func(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, in *api.AuthenticateGoogleRequest) (*api.AuthenticateGoogleRequest, error) {
				in.ImportEmail, in.Username = no, ""
				return in, nil
			})
		},
		func() error {
			return hooks.RegisterBeforeLinkApple(func(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, in *api.LinkAppleRequest) (*api.LinkAppleRequest, error) {
				in.ImportEmail = no
				return in, nil
			})
		},
		func() error {
			return hooks.RegisterBeforeLinkGoogle(func(ctx context.Context, logger runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, in *api.LinkGoogleRequest) (*api.LinkGoogleRequest, error) {
				in.ImportEmail = no
				// Sans pseudonyme garanti, la liaison recopierait le nom Google : refusée.
				if err := write(ctx, logger, db, "liaison Google", fillDisplayName, userOf(ctx)); err != nil {
					return nil, runtime.NewError("internal error", codeInternal)
				}
				return in, nil
			})
		},
		func() error {
			return hooks.RegisterAfterAuthenticateGoogle(func(ctx context.Context, logger runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, out *api.Session, _ *api.AuthenticateGoogleRequest) error {
				return write(ctx, logger, db, "connexion Google", dropProviderProfile, userOf(ctx), out.GetCreated())
			})
		},
		func() error {
			return hooks.RegisterAfterLinkGoogle(func(ctx context.Context, logger runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, _ *api.LinkGoogleRequest) error {
				return write(ctx, logger, db, "liaison Google", dropProviderProfile, userOf(ctx), false)
			})
		},
		func() error {
			return hooks.RegisterAfterAuthenticateDevice(func(ctx context.Context, logger runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, out *api.Session, _ *api.AuthenticateDeviceRequest) error {
				if !out.GetCreated() {
					return nil
				}
				return write(ctx, logger, db, "création d'un compte", fillDisplayName, userOf(ctx))
			})
		},
	}
	for _, step := range steps {
		if err := step(); err != nil {
			return err
		}
	}
	return nil
}

func userOf(ctx context.Context) string {
	userID, _ := ctx.Value(runtime.RUNTIME_CTX_USER_ID).(string)
	return userID
}

// write lance une écriture d'un hook. L'erreur est journalisée sans l'identifiant du joueur.
func write(ctx context.Context, logger runtime.Logger, db Execer, what, query string, args ...any) error {
	if _, err := db.ExecContext(ctx, query, args...); err != nil {
		logger.Error("%s : profil du compte non nettoyé : %v", what, err)
		return err
	}
	return nil
}
