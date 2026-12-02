package squad

import (
	"context"
	"encoding/json"
	"errors"
	"slices"
	"strings"
	"testing"
	"time"

	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// loadState lit l'état des joueurs du harnais, comme encounter.Service.LoadState.
func (h *harness) loadState(_ context.Context, userID string) (*profile.State, error) {
	if userID == "broken" {
		return nil, errors.New("base injoignable")
	}
	return h.state(userID), nil
}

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
	var state profile.State
	if err := json.Unmarshal([]byte(params["state"].(string)), &state); err != nil {
		return "", err
	}
	f.matches[id] = New(f.h.s.deps, id, params["creator"].(string), params["name"].(string), &state, params["cell"].(string), f.h.now)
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
	service := &Service{Matches: matches, Resolution: 9, LoadState: h.loadState, Now: func() time.Time { return h.now }}

	if got := errorCode(callRPC(t, service.HandleCreateSquad, "host", `{"cell":"bad"}`)); got != "INVALID_ARGUMENT" {
		t.Errorf("cellule invalide : %q", got)
	}
	created := callRPC(t, service.HandleCreateSquad, "host", `{"cell":"891f1d48a37ffff"}`)
	matchID, token := created["match_id"].(string), created["join_token"].(string)
	expires, _ := time.Parse(time.RFC3339, created["join_token_expires_at"].(string))
	if matchID == "" || len(token) != 43 || expires.Sub(h.now) != JoinTokenTTL || matches.params["cell"] != "891f1d48a37ffff" {
		t.Fatalf("création : %v", created)
	}
	// L'hôte redemande : même match, nouveau jeton (ADR 0011 : un jeton par entrée).
	for _, user := range []string{"p2", "p3", "p4"} {
		if out := callRPC(t, service.HandleJoinSquad, user, `{"join_token":"`+token+`"}`); out["match_id"] != matchID {
			t.Fatalf("%s : %v", user, out)
		}
		again := callRPC(t, service.HandleCreateSquad, "host", `{}`)
		if again["match_id"] != matchID || again["join_token"] == token || len(matches.matches) != 1 {
			t.Fatalf("nouveau jeton : %v", again)
		}
		token = again["join_token"].(string)
	}
	cases := map[string]string{
		`{"join_token":"` + token + `"}`:                   "SQUAD_FULL",
		`{"join_token":""}`:                                "INVALID_ARGUMENT",
		`{"join_token":"opaque"}`:                          "NOT_FOUND",
		`{"join_token":"` + strings.Repeat("A", 43) + `"}`: "NOT_FOUND",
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
	// Les jetons échus depuis plus d'une heure sont oubliés du service.
	h.now = h.now.Add(2 * time.Hour)
	callRPC(t, service.HandleCreateSquad, "host", `{}`)
	if len(service.routes) != 1 || service.matchOfToken(token) != "" {
		t.Errorf("jetons gardés : %d", len(service.routes))
	}
}

// fakeAccounts donne les pseudonymes ; un compte absent est illisible.
type fakeAccounts map[string]string

func (f fakeAccounts) DisplayName(_ context.Context, userID string) (string, error) {
	if name, ok := f[userID]; ok {
		return name, nil
	}
	return "illisible", errors.New("compte illisible") // le nom rendu avec une erreur ne compte pas
}

// ADR 0015 : SquadRoster porte le pseudonyme de chaque membre, lu par rpc_create_squad et
// rpc_join_squad ; vide s'il est illisible, sans refuser l'entrée.
func TestRosterCarriesDisplayNames(t *testing.T) {
	h := newHarness(t)
	matches := &fakeMatches{h: h, matches: map[string]*Squad{}}
	service := &Service{Matches: matches, Resolution: 9, LoadState: h.loadState, Accounts: fakeAccounts{"host": "Zoé la Rouge", "p2": "Bob"}}
	created := callRPC(t, service.HandleCreateSquad, "host", `{}`)
	matchID, token := created["match_id"].(string), created["join_token"].(string)
	for _, user := range []string{"p2", "p3"} {
		if out := callRPC(t, service.HandleJoinSquad, user, `{"join_token":"`+token+`"}`); out["match_id"] != matchID {
			t.Fatalf("%s : %v", user, out)
		}
		token = callRPC(t, service.HandleCreateSquad, "host", `{}`)["join_token"].(string)
	}
	s := matches.matches[matchID]
	for _, user := range []string{"host", "p2", "p3"} {
		s.Connect(user, h.now)
	}
	var names []string
	for _, r := range find(h, matchpb.OpCode_OP_CODE_SQUAD_ROSTER, "p3", s.Drain(), func() *matchpb.SquadRoster { return &matchpb.SquadRoster{} }) {
		names = names[:0]
		for _, seat := range r.GetSeats() {
			names = append(names, seat.GetUserId()+":"+seat.GetDisplayName())
		}
	}
	if want := []string{"host:Zoé la Rouge", "p2:Bob", "p3:"}; !slices.Equal(names, want) {
		t.Errorf("pseudonymes du dernier SquadRoster : %v, attendu %v", names, want)
	}
	if service.Accounts = nil; service.displayName(context.Background(), "host") != "" {
		t.Error("sans comptes : pseudonyme vide")
	}
}

// ADR 0008, point 8 : tout membre d'un match ouvert, l'hôte courant compris, obtient un
// jeton de ce match ; la place est oubliée (Forget) à sa libération et à la fermeture.
func TestTokenForAnyMember(t *testing.T) {
	h := newHarness(t)
	matches := &fakeMatches{h: h, matches: map[string]*Squad{}}
	service := &Service{Matches: matches, Resolution: 9, LoadState: h.loadState}
	h.s.deps.Left = service.Forget
	created := callRPC(t, service.HandleCreateSquad, "host", `{}`)
	matchID := created["match_id"].(string)
	callRPC(t, service.HandleJoinSquad, "p2", `{"join_token":"`+created["join_token"].(string)+`"}`)
	squad := matches.matches[matchID]
	squad.Connect("host", h.now)
	squad.Connect("p2", h.now)
	if out := callRPC(t, service.HandleCreateSquad, "p2", `{}`); out["match_id"] != matchID || len(matches.matches) != 1 {
		t.Fatalf("jeton d'un membre qui n'a pas créé : %v", out)
	}
	squad.Disconnect("host", h.now)
	squad.Step(h.now.Add(31 * time.Second)) // place de l'hôte libérée : oubliée
	if out := callRPC(t, service.HandleCreateSquad, "p2", `{}`); out["match_id"] != matchID || service.seats["host"] != "" {
		t.Fatalf("jeton après le départ du créateur : %v, places %v", out, service.seats)
	}
	squad.Close(h.now)
	if len(service.seats) != 0 {
		t.Errorf("places après la fermeture : %v", service.seats)
	}
}

// Relecture, N8 : l'état du joueur est lu par le RPC, hors de la boucle du match ; un
// échec refuse l'entrée au lieu de partir d'un état vierge.
func TestStateReadOutsideTheLoop(t *testing.T) {
	h := newHarness(t)
	matches := &fakeMatches{h: h, matches: map[string]*Squad{}}
	service := &Service{Matches: matches, Resolution: 9, LoadState: h.loadState}
	if _, err := rpc.Call(context.Background(), service.HandleCreateSquad, "broken", `{}`); err == nil || len(matches.matches) != 0 {
		t.Errorf("création sans état lisible : %v", err)
	}
	h.states["p2"] = &profile.State{UserID: "p2", XP: 8400}
	created := callRPC(t, service.HandleCreateSquad, "host", `{}`)
	token := created["join_token"].(string)
	if _, err := rpc.Call(context.Background(), service.HandleJoinSquad, "broken", `{"join_token":"`+token+`"}`); err == nil {
		t.Error("entrée sans état lisible acceptée")
	}
	callRPC(t, service.HandleJoinSquad, "p2", `{"join_token":"`+token+`"}`)
	squad := matches.matches[created["match_id"].(string)]
	squad.Connect("p2", h.now)
	if squad.level(squad.members["p2"]) != 8 || squad.CanJoin("broken") {
		t.Errorf("état lu par le RPC : niveau %d", squad.level(squad.members["p2"]))
	}
	token = callRPC(t, service.HandleCreateSquad, "host", `{}`)["join_token"].(string)
	if reply := squad.Signal(`{"op":"join","user_id":"p3","token":"`+token+`"}`, h.now); !strings.Contains(reply, "INVALID_ARGUMENT") || squad.tokens[token].usedBy != "" {
		t.Errorf("place sans état : %s", reply)
	}
}

// Relecture, N9 : une place réservée sans connexion est libérée à l'échéance du jeton
// qui l'a obtenue.
func TestReservedSeatFreedAtTokenExpiry(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	token := h.signal("token", "host", "").Token
	h.advance(100 * time.Second)
	h.signal("join", "p2", token)
	h.advance(19 * time.Second)
	if !h.s.CanJoin("p2") {
		t.Fatal("place libérée avant l'échéance du jeton")
	}
	h.advance(2 * time.Second)
	if h.s.CanJoin("p2") || !slices.Contains(h.left, "p2") {
		t.Errorf("place gardée après l'échéance du jeton : %v", h.left)
	}
}
