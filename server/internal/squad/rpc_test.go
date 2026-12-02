package squad

import (
	"context"
	"encoding/json"
	"strings"
	"testing"
	"time"

	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// fakeMatches fait tourner les matchs en mémoire, comme le registre de Nakama.
type fakeMatches struct {
	h       *harness
	matches map[string]*Squad
	params  map[string]any
	created int
}

func (f *fakeMatches) MatchCreate(_ context.Context, module string, params map[string]any) (string, error) {
	id := strings.Repeat("a", 8) + "-0000-4000-8000-00000000000" + string(rune('0'+f.created)) + ".unbot"
	f.params, f.created = params, f.created+1
	f.matches[id] = New(f.h.s.deps, id, params["creator"].(string), params["cell"].(string), f.h.now)
	if module != ModuleName {
		panic(module)
	}
	return id, nil
}

func (f *fakeMatches) MatchSignal(_ context.Context, id, data string) (string, error) {
	s := f.matches[id]
	if s == nil {
		return "", runtime.ErrMatchNotFound
	}
	return s.Signal(data, f.h.now), nil
}

func callRPC(t *testing.T, handler rpc.Handler, userID, payload string) map[string]any {
	t.Helper()
	body, err := rpc.Call(context.Background(), handler, userID, payload)
	if err != nil {
		t.Fatal(err)
	}
	var out map[string]any
	if err := json.Unmarshal([]byte(body), &out); err != nil {
		t.Fatal(err)
	}
	return out
}

func errorCode(out map[string]any) string {
	envelope, _ := out["error"].(map[string]any)
	code, _ := envelope["code"].(string)
	return code
}

func TestCreateAndJoinSquad(t *testing.T) {
	h := newHarness(t)
	matches := &fakeMatches{h: h, matches: map[string]*Squad{}}
	service := &Service{Matches: matches, Resolution: 9}

	if got := errorCode(callRPC(t, service.HandleCreateSquad, "host", `{"cell":"bad"}`)); got != "INVALID_ARGUMENT" {
		t.Errorf("cellule invalide : %q", got)
	}
	created := callRPC(t, service.HandleCreateSquad, "host", `{"cell":"891f1d48a37ffff"}`)
	matchID, token := created["match_id"].(string), created["join_token"].(string)
	expires, _ := time.Parse(time.RFC3339, created["join_token_expires_at"].(string))
	if matchID == "" || MatchIDOfToken(token) != matchID || expires.Sub(h.now) != JoinTokenTTL || matches.params["cell"] != "891f1d48a37ffff" {
		t.Fatalf("création : %v", created)
	}
	// L'hôte redemande : même match, nouveau jeton.
	again := callRPC(t, service.HandleCreateSquad, "host", `{}`)
	if again["match_id"] != matchID || again["join_token"] == token || len(matches.matches) != 1 {
		t.Errorf("nouveau jeton : %v", again)
	}
	for _, user := range []string{"p2", "p3", "p4"} {
		if out := callRPC(t, service.HandleJoinSquad, user, `{"join_token":"`+token+`"}`); out["match_id"] != matchID {
			t.Fatalf("%s : %v", user, out)
		}
	}
	cases := map[string]string{
		`{"join_token":"` + token + `"}`:                       "SQUAD_FULL",
		`{"join_token":""}`:                                    "INVALID_ARGUMENT",
		`{"join_token":"opaque"}`:                              "NOT_FOUND",
		`{"join_token":"` + strings.Repeat("0", 32) + `.x.y"}`: "NOT_FOUND",
	}
	for payload, want := range cases {
		if got := errorCode(callRPC(t, service.HandleJoinSquad, "p5", payload)); got != want {
			t.Errorf("%s : %q, attendu %q", payload, got, want)
		}
	}
	h.now = h.now.Add(JoinTokenTTL + time.Second)
	if got := errorCode(callRPC(t, service.HandleJoinSquad, "p5", `{"join_token":"`+token+`"}`)); got != "EXPIRED" {
		t.Errorf("jeton expiré : %q", got)
	}
	// Match fermé : le jeton ne mène plus nulle part, l'hôte en recrée un.
	delete(matches.matches, matchID)
	if got := errorCode(callRPC(t, service.HandleJoinSquad, "p5", `{"join_token":"`+token+`"}`)); got != "NOT_FOUND" {
		t.Errorf("match fermé : %q", got)
	}
	if out := callRPC(t, service.HandleCreateSquad, "host", `{}`); out["match_id"] == matchID || len(matches.matches) != 1 {
		t.Errorf("recréation : %v", out)
	}
}
