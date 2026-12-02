package module

import (
	"context"
	"database/sql"
	"errors"
	"testing"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"
	"google.golang.org/protobuf/types/known/wrapperspb"
)

type (
	updateAccountHook = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.UpdateAccountRequest) (*api.UpdateAccountRequest, error)
	authDeviceHook    = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.AuthenticateDeviceRequest) (*api.AuthenticateDeviceRequest, error)
)

func (f *fakeRegistrar) RegisterBeforeUpdateAccount(fn updateAccountHook) error {
	return f.keep("RegisterBeforeUpdateAccount", fn)
}

func (f *fakeRegistrar) RegisterBeforeAuthenticateDevice(fn authDeviceHook) error {
	return f.keep("RegisterBeforeAuthenticateDevice", fn)
}

// refusal rend le message et le code d'une erreur de hook, ou "" et 0.
func refusal(err error) (string, int) {
	var e *runtime.Error
	if errors.As(err, &e) {
		return e.Message, e.Code
	}
	return "", 0
}

func TestAccountUpdateGuard(t *testing.T) {
	f, err := initModule(t, "../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	update, ok := f.reg.hooks["RegisterBeforeUpdateAccount"].(updateAccountHook)
	if !ok {
		t.Fatal("hook de mise à jour du compte non enregistré par Init")
	}
	s := wrapperspb.String
	// Admis : pseudonyme normalisé. Un champ envoyé vide est ignoré (docs/rpc.md) : Nakama
	// écrirait lang_tag = NULL, refusé par la base (HTTP 500). Sans aucun champ à écrire,
	// le pseudonyme actuel est réécrit à l'identique : Nakama refuserait une mise à jour vide.
	ctx := context.WithValue(context.Background(), runtime.RUNTIME_CTX_USER_ID, userID) //nolint:revive,staticcheck // clé imposée par Nakama
	for _, c := range []struct {
		in   *api.UpdateAccountRequest
		want string
	}{
		{&api.UpdateAccountRequest{DisplayName: s("  Zoé  la Rouge ")}, "Zoé la Rouge"},
		{&api.UpdateAccountRequest{DisplayName: s("Zoé"), LangTag: s(""), Username: s("")}, "Zoé"},
		{&api.UpdateAccountRequest{DisplayName: s("  ")}, "Pseudo"},
		{&api.UpdateAccountRequest{LangTag: s("")}, "Pseudo"},
		{&api.UpdateAccountRequest{Username: s(""), AvatarUrl: s(""), LangTag: s(""), Location: s(""), Timezone: s("")}, "Pseudo"},
		{&api.UpdateAccountRequest{}, "Pseudo"},
	} {
		out, err := update(ctx, f.logger, nil, nil, c.in)
		if err != nil || out.GetDisplayName().GetValue() != c.want || out.GetUsername() != nil || out.GetAvatarUrl() != nil ||
			out.GetLangTag() != nil || out.GetLocation() != nil || out.GetTimezone() != nil {
			t.Errorf("%v : %v, %v ; attendu le seul pseudonyme %q", c.in, out, err, c.want)
		}
	}
	// Relecture du pseudonyme actuel en panne : erreur interne, rien n'est écrit.
	f.nk.failWith = errors.New("panne")
	if out, err := update(ctx, f.logger, nil, nil, &api.UpdateAccountRequest{LangTag: s("")}); out != nil || err == nil {
		t.Errorf("relecture en panne : %v, %v", out, err)
	}
	if out, err := update(ctx, f.logger, nil, nil, &api.UpdateAccountRequest{DisplayName: s("Zoé")}); err != nil || out.GetDisplayName().GetValue() != "Zoé" {
		t.Errorf("pseudonyme sans relecture : %v, %v", out, err)
	}
	f.nk.failWith = nil
	// Refusés en entier, avec le code de la raison.
	for _, c := range []struct {
		in   *api.UpdateAccountRequest
		want string
	}{
		{&api.UpdateAccountRequest{DisplayName: s("Connard")}, "PSEUDONYM_FORBIDDEN"},
		{&api.UpdateAccountRequest{DisplayName: s("ab")}, "PSEUDONYM_LENGTH"},
		{&api.UpdateAccountRequest{DisplayName: s("Robot🤖")}, "PSEUDONYM_CHARACTERS"},
		{&api.UpdateAccountRequest{Username: s("Connard")}, "ACCOUNT_FIELD_READ_ONLY"},
		{&api.UpdateAccountRequest{DisplayName: s("Pseudo"), AvatarUrl: s("https://exemple.fr/a.png")}, "ACCOUNT_FIELD_READ_ONLY"},
		{&api.UpdateAccountRequest{LangTag: s("fr")}, "ACCOUNT_FIELD_READ_ONLY"},
		{&api.UpdateAccountRequest{Location: s("Paris")}, "ACCOUNT_FIELD_READ_ONLY"},
		{&api.UpdateAccountRequest{Timezone: s("Europe/Paris")}, "ACCOUNT_FIELD_READ_ONLY"},
	} {
		out, err := update(context.Background(), f.logger, nil, nil, c.in)
		if message, code := refusal(err); out != nil || message != c.want || code != codeInvalidArgument {
			t.Errorf("%v : %v, %q (code %d) ; attendu %s", c.in, out, message, code, c.want)
		}
	}
}

// Le nom d'utilisateur demandé à la création d'un compte est ignoré : Nakama le tire au
// hasard.
func TestDeviceAuthenticationDropsTheUsername(t *testing.T) {
	f, err := initModule(t, "../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	device, ok := f.reg.hooks["RegisterBeforeAuthenticateDevice"].(authDeviceHook)
	if !ok {
		t.Fatal("hook d'authentification par appareil non enregistré par Init")
	}
	in := &api.AuthenticateDeviceRequest{Account: &api.AccountDevice{Id: "appareil-0123456789"}, Username: "Connard"}
	if out, err := device(context.Background(), f.logger, nil, nil, in); err != nil || out.GetUsername() != "" || out.GetAccount().GetId() != "appareil-0123456789" {
		t.Errorf("authentification : %v, %v", out, err)
	}
}

func TestAccountGuardsRegistrationFailures(t *testing.T) {
	for _, name := range []string{"RegisterBeforeUpdateAccount", "RegisterBeforeAuthenticateDevice"} {
		if err := registerAccountGuards(&fakeRegistrar{failHook: name}, accounts{&fakeNakama{}}); err == nil {
			t.Errorf("%s refusé sans erreur", name)
		}
		if _, err := initModule(t, "../../../balance", func(r *fakeRegistrar) { r.failHook = name }); err == nil {
			t.Errorf("Init sans %s : chargé quand même", name)
		}
	}
}
