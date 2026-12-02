package module

import (
	"context"
	"database/sql"
	"errors"
	"fmt"
	"strings"
	"testing"
	"time"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"
	"google.golang.org/protobuf/types/known/wrapperspb"
)

type (
	authAppleHook   = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.AuthenticateAppleRequest) (*api.AuthenticateAppleRequest, error)
	authGoogleHook  = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.AuthenticateGoogleRequest) (*api.AuthenticateGoogleRequest, error)
	linkAppleHook   = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.LinkAppleRequest) (*api.LinkAppleRequest, error)
	linkGoogleHook  = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.LinkGoogleRequest) (*api.LinkGoogleRequest, error)
	afterGoogleAuth = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.Session, *api.AuthenticateGoogleRequest) error
	afterGoogleLink = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.LinkGoogleRequest) error
	afterDeviceAuth = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.Session, *api.AuthenticateDeviceRequest) error
)

func (f *fakeRegistrar) RegisterBeforeAuthenticateApple(fn authAppleHook) error {
	return f.keep("RegisterBeforeAuthenticateApple", fn)
}

func (f *fakeRegistrar) RegisterBeforeAuthenticateGoogle(fn authGoogleHook) error {
	return f.keep("RegisterBeforeAuthenticateGoogle", fn)
}

func (f *fakeRegistrar) RegisterBeforeLinkApple(fn linkAppleHook) error {
	return f.keep("RegisterBeforeLinkApple", fn)
}

func (f *fakeRegistrar) RegisterBeforeLinkGoogle(fn linkGoogleHook) error {
	return f.keep("RegisterBeforeLinkGoogle", fn)
}

func (f *fakeRegistrar) RegisterAfterAuthenticateGoogle(fn afterGoogleAuth) error {
	return f.keep("RegisterAfterAuthenticateGoogle", fn)
}

func (f *fakeRegistrar) RegisterAfterLinkGoogle(fn afterGoogleLink) error {
	return f.keep("RegisterAfterLinkGoogle", fn)
}

func (f *fakeRegistrar) RegisterAfterAuthenticateDevice(fn afterDeviceAuth) error {
	return f.keep("RegisterAfterAuthenticateDevice", fn)
}

// fakeExecer note les écritures, sous la forme « requête arguments ».
type fakeExecer struct {
	writes []string
	fail   error
}

func (e *fakeExecer) ExecContext(_ context.Context, query string, args ...any) (sql.Result, error) {
	e.writes = append(e.writes, fmt.Sprint(query, args))
	return nil, e.fail
}

func providerHooks(t *testing.T) (*fakeRegistrar, *fakeExecer) {
	t.Helper()
	reg, db := &fakeRegistrar{}, &fakeExecer{}
	if err := registerProviderGuards(reg, db); err != nil {
		t.Fatal(err)
	}
	return reg, db
}

func playerCtx() context.Context {
	return context.WithValue(context.Background(), runtime.RUNTIME_CTX_USER_ID, userID) //nolint:revive,staticcheck // clé imposée par Nakama
}

// Les quatre appels Apple et Google n'importent jamais l'adresse électronique, quoi
// qu'envoie le client ; les connexions ignorent le nom d'utilisateur demandé.
func TestProviderCallsNeverImportTheEmail(t *testing.T) {
	reg, _ := providerHooks(t)
	ctx, logger := playerCtx(), &fakeLogger{}
	for _, importEmail := range []*wrapperspb.BoolValue{nil, wrapperspb.Bool(true), wrapperspb.Bool(false)} {
		apple, err := reg.hooks["RegisterBeforeAuthenticateApple"].(authAppleHook)(ctx, logger, nil, nil,
			&api.AuthenticateAppleRequest{Account: &api.AccountApple{Token: "jeton"}, ImportEmail: importEmail, Username: "Connard"})
		if err != nil || apple.GetImportEmail() == nil || apple.GetImportEmail().GetValue() || apple.GetUsername() != "" || apple.GetAccount().GetToken() != "jeton" {
			t.Errorf("connexion Apple (import %v) : %v, %v", importEmail, apple, err)
		}
		google, err := reg.hooks["RegisterBeforeAuthenticateGoogle"].(authGoogleHook)(ctx, logger, nil, nil,
			&api.AuthenticateGoogleRequest{Account: &api.AccountGoogle{Token: "jeton"}, ImportEmail: importEmail, Username: "Connard"})
		if err != nil || google.GetImportEmail() == nil || google.GetImportEmail().GetValue() || google.GetUsername() != "" || google.GetAccount().GetToken() != "jeton" {
			t.Errorf("connexion Google (import %v) : %v, %v", importEmail, google, err)
		}
		linkApple, err := reg.hooks["RegisterBeforeLinkApple"].(linkAppleHook)(ctx, logger, nil, nil,
			&api.LinkAppleRequest{Account: &api.AccountApple{Token: "jeton"}, ImportEmail: importEmail})
		if err != nil || linkApple.GetImportEmail() == nil || linkApple.GetImportEmail().GetValue() {
			t.Errorf("liaison Apple (import %v) : %v, %v", importEmail, linkApple, err)
		}
		linkGoogle, err := reg.hooks["RegisterBeforeLinkGoogle"].(linkGoogleHook)(ctx, logger, nil, nil,
			&api.LinkGoogleRequest{Account: &api.AccountGoogle{Token: "jeton"}, ImportEmail: importEmail})
		if err != nil || linkGoogle.GetImportEmail() == nil || linkGoogle.GetImportEmail().GetValue() {
			t.Errorf("liaison Google (import %v) : %v, %v", importEmail, linkGoogle, err)
		}
	}
}

// Nom et photo du compte Google : pseudonyme garanti avant la liaison, photo effacée
// après ; après une connexion qui crée le compte, nom Google remplacé.
func TestGoogleNameAndPhotoAreNotKept(t *testing.T) {
	reg, db := providerHooks(t)
	ctx, logger := playerCtx(), &fakeLogger{}
	if _, err := reg.hooks["RegisterBeforeLinkGoogle"].(linkGoogleHook)(ctx, logger, nil, nil, &api.LinkGoogleRequest{}); err != nil {
		t.Fatal(err)
	}
	if err := reg.hooks["RegisterAfterLinkGoogle"].(afterGoogleLink)(ctx, logger, nil, nil, &api.LinkGoogleRequest{}); err != nil {
		t.Fatal(err)
	}
	for _, created := range []bool{true, false} {
		if err := reg.hooks["RegisterAfterAuthenticateGoogle"].(afterGoogleAuth)(ctx, logger, nil, nil, &api.Session{Created: created}, &api.AuthenticateGoogleRequest{}); err != nil {
			t.Fatal(err)
		}
	}
	want := []string{
		fmt.Sprint(fillDisplayName, []any{userID}),
		fmt.Sprint(dropProviderProfile, []any{userID, false}),
		fmt.Sprint(dropProviderProfile, []any{userID, true}),
		fmt.Sprint(dropProviderProfile, []any{userID, false}),
	}
	if fmt.Sprint(db.writes) != fmt.Sprint(want) {
		t.Errorf("écritures %q, attendu %q", db.writes, want)
	}
}

// Un compte créé par appareil reçoit son nom d'utilisateur comme pseudonyme ; une simple
// connexion n'écrit rien.
func TestDeviceAccountGetsADisplayName(t *testing.T) {
	reg, db := providerHooks(t)
	hook := reg.hooks["RegisterAfterAuthenticateDevice"].(afterDeviceAuth)
	if err := hook(playerCtx(), &fakeLogger{}, nil, nil, &api.Session{Created: false}, &api.AuthenticateDeviceRequest{}); err != nil || len(db.writes) != 0 {
		t.Fatalf("connexion d'un compte existant : %v, écritures %q", err, db.writes)
	}
	if err := hook(playerCtx(), &fakeLogger{}, nil, nil, &api.Session{Created: true}, &api.AuthenticateDeviceRequest{}); err != nil ||
		len(db.writes) != 1 || db.writes[0] != fmt.Sprint(fillDisplayName, []any{userID}) {
		t.Errorf("création : %v, écritures %q", err, db.writes)
	}
}

// Base en panne : la liaison Google est refusée (sans pseudonyme garanti, Nakama
// recopierait le nom) ; les hooks d'après journalisent sans identifiant de joueur.
func TestProviderGuardsWithBrokenDatabase(t *testing.T) {
	reg, db := providerHooks(t)
	db.fail = errors.New("base injoignable")
	ctx, logger := playerCtx(), &fakeLogger{}
	out, err := reg.hooks["RegisterBeforeLinkGoogle"].(linkGoogleHook)(ctx, logger, nil, nil, &api.LinkGoogleRequest{})
	if message, code := refusal(err); out != nil || code != codeInternal || message != "internal error" {
		t.Errorf("liaison Google sans base : %v, %v", out, err)
	}
	if err := reg.hooks["RegisterAfterAuthenticateGoogle"].(afterGoogleAuth)(ctx, logger, nil, nil, &api.Session{Created: true}, &api.AuthenticateGoogleRequest{}); err == nil {
		t.Error("connexion Google sans base : pas d'erreur")
	}
	if !logger.contains("ERROR connexion Google : profil du compte non nettoyé : base injoignable") || logger.contains(userID) {
		t.Errorf("journal : %q", logger.lines)
	}
}

func TestProviderGuardsRegistrationFailures(t *testing.T) {
	names := []string{
		"RegisterBeforeAuthenticateApple", "RegisterBeforeAuthenticateGoogle", "RegisterBeforeLinkApple", "RegisterBeforeLinkGoogle",
		"RegisterAfterAuthenticateGoogle", "RegisterAfterLinkGoogle", "RegisterAfterAuthenticateDevice",
	}
	for _, name := range names {
		if err := registerProviderGuards(&fakeRegistrar{failHook: name}, &fakeExecer{}); err == nil {
			t.Errorf("%s refusé sans erreur", name)
		}
	}
	f, err := initModule(t, "../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	for _, name := range names {
		if f.reg.hooks[name] == nil {
			t.Errorf("Init n'enregistre pas %s", name)
		}
	}
	if _, err := initModule(t, "../../../balance", func(r *fakeRegistrar) { r.failHook = names[0] }); err == nil {
		t.Error("Init chargé sans les hooks Apple et Google")
	}
}

// ADR 0013, point 6 : la passe sur les comptes existants tourne dès le chargement (puis
// avec la rétention) ; une base en panne est journalisée sans arrêter le module. La
// requête elle-même est vérifiée contre le schéma de Nakama (test d'intégration).
func TestScrubAccountsRunsAtStartup(t *testing.T) {
	db := &fakeExecer{fail: errors.New("panne")}
	if _, err := scrubAccounts(context.Background(), db); err == nil || len(db.writes) != 1 ||
		!strings.Contains(db.writes[0], "avatar_url = NULL") || !strings.Contains(db.writes[0], "email = NULL") {
		t.Errorf("passe : %v, %q", err, db.writes)
	}
	f, err := initModule(t, "../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	deadline := time.Now().Add(5 * time.Second)
	for !f.logger.contains("ERROR comptes existants") && time.Now().Before(deadline) {
		time.Sleep(5 * time.Millisecond)
	}
	if !f.logger.contains("ERROR comptes existants : adresse, photo et pseudonyme non nettoyés") {
		t.Errorf("passe sur les comptes non lancée au chargement : %q", f.logger.lines)
	}
}
