package module

import (
	"context"
	"database/sql"
	"errors"
	"reflect"
	"slices"
	"testing"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/rtapi"
	"github.com/heroiclabs/nakama-common/runtime"
)

type (
	usersHook = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.GetUsersRequest) (*api.GetUsersRequest, error)
	statsHook = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule) error
	rtHook    = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *rtapi.Envelope) (*rtapi.Envelope, error)
)

// deniedFake a trois des méthodes de runtime.Initializer, et une de mauvais type.
type deniedFake struct {
	users  usersHook
	stats  statsHook
	rt     map[string]rtHook
	failRt error
}

func (f *deniedFake) RegisterBeforeGetUsers(fn usersHook) error           { f.users = fn; return nil }
func (f *deniedFake) RegisterBeforeGetMatchmakerStats(fn statsHook) error { f.stats = fn; return nil }
func (f *deniedFake) RegisterBeforeInvalid(int) error                     { return nil }
func (f *deniedFake) RegisterBeforeRt(id string, fn rtHook) error {
	if f.rt == nil {
		f.rt = map[string]rtHook{}
	}
	f.rt[id] = fn
	return f.failRt
}

func TestRegisterDeniedRefusesEachCall(t *testing.T) {
	f := &deniedFake{}
	if err := registerDenied(f, []string{"GetUsers", "GetMatchmakerStats"}, []string{"StatusFollow", "ChannelJoin"}); err != nil {
		t.Fatal(err)
	}
	ctx := context.Background()
	out, err := f.users(ctx, &fakeLogger{}, nil, nil, &api.GetUsersRequest{Ids: []string{userID}})
	if message, code := refusal(err); out != nil || message != errDisabled || code != codePermissionDenied {
		t.Errorf("GetUsers : %v, %v", out, err)
	}
	if message, code := refusal(f.stats(ctx, &fakeLogger{}, nil, nil)); message != errDisabled || code != codePermissionDenied {
		t.Error("GetMatchmakerStats ouvert")
	}
	envelope, err := f.rt["ChannelJoin"](ctx, &fakeLogger{}, nil, nil, &rtapi.Envelope{})
	if message, code := refusal(err); envelope != nil || message != errDisabled || code != codePermissionDenied || len(f.rt) != 2 {
		t.Errorf("ChannelJoin : %v, %v ; messages fermés %v", envelope, err, f.rt)
	}
}

func TestRegisterDeniedFailures(t *testing.T) {
	for label, c := range map[string]struct {
		apis, rt []string
		failRt   error
	}{
		"hook absent":                {[]string{"ListFriends"}, nil, nil},
		"type de hook inattendu":     {[]string{"Invalid"}, nil, nil},
		"enregistrement refusé (rt)": {nil, []string{"PartyCreate"}, errors.New("refus")},
	} {
		if err := registerDenied(&deniedFake{failRt: c.failRt}, c.apis, c.rt); err == nil {
			t.Errorf("%s : pas d'erreur", label)
		}
	}
	if err := registerDenied(struct{}{}, nil, []string{"PartyCreate"}); err == nil {
		t.Error("sans RegisterBeforeRt : pas d'erreur")
	}
}

// Chaque nom de deniedAPIs est un hook « avant » de runtime.Initializer (nakama-common
// v1.49.0) dont la fonction finit par une erreur ; les API du jeu restent ouvertes.
func TestDeniedAPIsExistInNakamaCommon(t *testing.T) {
	initializer := reflect.TypeFor[runtime.Initializer]()
	for _, name := range deniedAPIs {
		method, ok := initializer.MethodByName("RegisterBefore" + name)
		if !ok || method.Type.NumIn() != 1 || method.Type.In(0).Out(method.Type.In(0).NumOut()-1) != errorType {
			t.Errorf("RegisterBefore%s absent ou d'un autre type", name)
		}
	}
	if len(deniedAPIs) != 73 || len(deniedRt) != 23 {
		t.Errorf("%d API et %d messages fermés", len(deniedAPIs), len(deniedRt))
	}
	// ADR 0013 : le stockage est fermé, en lecture comme en écriture.
	for _, storage := range []string{"ReadStorageObjects", "ListStorageObjects", "WriteStorageObjects", "DeleteStorageObjects"} {
		if !slices.Contains(deniedAPIs, storage) {
			t.Errorf("%s reste ouvert", storage)
		}
	}
	// docs/rpc.md : liaison et déliaison Apple, Google et appareil restent ouvertes.
	for _, open := range []string{"AuthenticateDevice", "AuthenticateApple", "AuthenticateGoogle", "LinkApple", "LinkGoogle", "LinkDevice", "UnlinkApple",
		"UnlinkGoogle", "UnlinkDevice", "SessionRefresh", "SessionLogout", "GetAccount", "UpdateAccount", "DeleteAccount",
		"MatchJoin", "MatchLeave", "MatchDataSend", "Ping", "Pong"} {
		if slices.Contains(deniedAPIs, open) || slices.Contains(deniedRt, open) {
			t.Errorf("%s, utilisé par le jeu, est fermé", open)
		}
	}
}
