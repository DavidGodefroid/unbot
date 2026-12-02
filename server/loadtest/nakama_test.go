package main

import (
	"context"
	"encoding/json"
	"io"
	"math/rand/v2"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync"
	"testing"
	"time"
)

// fakeNakama imite l'API HTTP de Nakama et le module : authentification par appareil,
// puis RPC dont l'entrée arrive en chaîne JSON et la sortie repart dans « payload ».
type fakeNakama struct {
	mu        sync.Mutex
	calls     []string          // RPC reçus, dans l'ordre
	summaries []Summary         // résumés reçus par rpc_complete_encounter
	replies   map[string]string // sortie forcée par RPC (sinon une sortie valide)
	requests  int               // rpc_request_encounter reçus
	limited   int               // les « limited » premières demandes sont RATE_LIMITED
}

func (f *fakeNakama) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	body, _ := io.ReadAll(r.Body)
	if r.URL.Path == "/v2/account/authenticate/device" {
		user, _, ok := r.BasicAuth()
		var in struct{ ID string }
		_ = json.Unmarshal(body, &in)
		if !ok || user != "cle" || r.URL.Query().Get("create") != "true" || strings.HasSuffix(in.ID, "refus") {
			w.WriteHeader(http.StatusUnauthorized)
			return
		}
		_, _ = io.WriteString(w, `{"token":"jeton-`+in.ID+`"}`)
		return
	}
	id, found := strings.CutPrefix(r.URL.Path, "/v2/rpc/")
	if !found || !strings.HasPrefix(r.Header.Get("Authorization"), "Bearer jeton-") {
		w.WriteHeader(http.StatusUnauthorized)
		return
	}
	var payload string
	if json.Unmarshal(body, &payload) != nil {
		w.WriteHeader(http.StatusBadRequest)
		return
	}
	f.mu.Lock()
	defer f.mu.Unlock()
	f.calls = append(f.calls, id)
	out := `{"api_version":"1.0"}`
	switch id {
	case "rpc_request_encounter":
		f.requests++
		out = `{"api_version":"1.0","encounter_id":"e1","robots":[{"robot_id":1,"type":"SCOUT"},{"robot_id":2,"type":"BRUTE"}]}`
		if f.requests <= f.limited {
			out = `{"error":{"code":"RATE_LIMITED","message":"trop"}}`
		}
	case "rpc_complete_encounter":
		var s Summary
		if json.Unmarshal([]byte(payload), &s) != nil {
			w.WriteHeader(http.StatusBadRequest)
			return
		}
		f.summaries = append(f.summaries, s)
	}
	if reply, ok := f.replies[id]; ok {
		if reply == "500" {
			w.WriteHeader(http.StatusInternalServerError)
			return
		}
		out = reply
	}
	data, _ := json.Marshal(map[string]string{"payload": out})
	_, _ = w.Write(data)
}

func newClient(url string) *Client {
	return &Client{BaseURL: url, ServerKey: "cle", HTTP: &http.Client{Timeout: 5 * time.Second}, Recorder: NewRecorder()}
}

// stopAfter rend une attente immédiate qui arrête le joueur à la n-ième, et la liste des
// durées demandées.
func stopAfter(n int) (func(context.Context, time.Duration) bool, *[]time.Duration) {
	var waits []time.Duration
	return func(_ context.Context, d time.Duration) bool {
		waits = append(waits, d)
		return len(waits) < n
	}, &waits
}

// Un joueur suit le parcours d'un vrai joueur : connexion, profil, cellule, puis des
// groupes (demande, combat, résumé, profil, classements un groupe sur trois, pause).
func TestPlayerPlaysLikeARealPlayer(t *testing.T) {
	fake := &fakeNakama{}
	server := httptest.NewServer(fake)
	defer server.Close()
	_, game := loadGame(t)
	sleep, waits := stopAfter(6) // trois groupes : combat puis pause pour chacun
	client := newClient(server.URL)
	p := &Player{Client: client, Game: game, DeviceID: "appareil", RNG: rand.New(rand.NewPCG(3, 3)),
		Behavior: Behavior{Cells: []string{"891f1d48a37ffff"}, DeathRate: 0, Sleep: sleep}}
	p.Run(context.Background())

	var groups []string
	for _, call := range fake.calls {
		if call != "rpc_enter_cell" { // le joueur change parfois de cellule
			groups = append(groups, call)
		}
	}
	want := "rpc_get_profile rpc_request_encounter rpc_complete_encounter rpc_get_profile " +
		"rpc_request_encounter rpc_complete_encounter rpc_get_profile " +
		"rpc_request_encounter rpc_complete_encounter rpc_get_profile rpc_get_leaderboard"
	if got := strings.Join(groups, " "); got != want {
		t.Errorf("appels :\n%s\nattendu :\n%s", got, want)
	}
	if fake.calls[1] != "rpc_enter_cell" {
		t.Errorf("le joueur n'entre pas dans sa cellule après le profil : %v", fake.calls)
	}
	if len(fake.summaries) != 3 || fake.summaries[0].EncounterID != "e1" || len(fake.summaries[0].Kills) != 2 {
		t.Fatalf("résumés : %+v", fake.summaries)
	}
	// Le combat dure ce que dit le résumé, la pause suit les réglages.
	if (*waits)[0] != time.Duration(fake.summaries[0].DurationMs)*time.Millisecond {
		t.Errorf("combat de %v pour un résumé de %d ms", (*waits)[0], fake.summaries[0].DurationMs)
	}
	if d := (*waits)[1]; d < game.groupDelay[0] || d > game.groupDelay[1] {
		t.Errorf("pause de %v", d)
	}
	r := client.Recorder
	if r.players != 1 || r.encounter != (Encounters{Issued: 3, Completed: 3}) {
		t.Errorf("joueurs %d, rencontres %+v", r.players, r.encounter)
	}
}

// Limite horaire atteinte : le joueur attend la part d'une heure d'une demande, sans
// combat ; RATE_LIMITED n'est pas compté comme un échec.
func TestPlayerWaitsWhenRateLimited(t *testing.T) {
	fake := &fakeNakama{limited: 1, replies: map[string]string{"rpc_complete_encounter": `{"error":{"code":"IMPLAUSIBLE"}}`}}
	server := httptest.NewServer(fake)
	defer server.Close()
	_, game := loadGame(t)
	sleep, waits := stopAfter(3) // limite, combat, pause
	client := newClient(server.URL)
	p := &Player{Client: client, Game: game, DeviceID: "appareil", RNG: rand.New(rand.NewPCG(1, 1)),
		Behavior: Behavior{Cells: []string{"891f1d48a37ffff"}, Sleep: sleep}}
	p.Run(context.Background())
	if want := time.Hour / time.Duration(game.perHour); (*waits)[0] != want {
		t.Errorf("attente de %v après RATE_LIMITED, attendu %v", (*waits)[0], want)
	}
	stats := byOp(client.Recorder.Snapshot(time.Second))
	if s := stats["rpc_request_encounter"]; s.Codes["RATE_LIMITED"] != 1 || s.Failures != 0 {
		t.Errorf("demandes : %+v", s)
	}
	if s := stats["rpc_complete_encounter"]; s.Failures != 1 || client.Recorder.encounter.Implausible != 1 {
		t.Errorf("résumé rejeté : %+v, %+v", s, client.Recorder.encounter)
	}
}

// Un joueur refusé à la connexion s'arrête sans rien appeler d'autre.
func TestPlayerStopsWhenAuthenticationFails(t *testing.T) {
	fake := &fakeNakama{}
	server := httptest.NewServer(fake)
	defer server.Close()
	_, game := loadGame(t)
	client := newClient(server.URL)
	p := &Player{Client: client, Game: game, DeviceID: "refus", RNG: rand.New(rand.NewPCG(1, 1)),
		Behavior: Behavior{Cells: []string{"c"}, Sleep: func(context.Context, time.Duration) bool { return true }}}
	p.Run(context.Background())
	if len(fake.calls) != 0 || client.Recorder.players != 0 {
		t.Errorf("appels après un refus : %v", fake.calls)
	}
	if s := byOp(client.Recorder.Snapshot(time.Second))["authenticate"]; s.Codes["HTTP_401"] != 1 || s.Failures != 1 {
		t.Errorf("authentification : %+v", s)
	}
}

// Codes enregistrés : réponse sans jeton, erreur sans code, sortie illisible, statut
// 500, serveur injoignable, et appel interrompu par l'arrêt du test (non compté).
func TestClientRecordsEachOutcome(t *testing.T) {
	fake := &fakeNakama{replies: map[string]string{
		"sans_code": `{"error":{}}`, "illisible": `pas du json`, "panne": "500", "rpc_get_profile": `{"level":"trois"}`,
	}}
	server := httptest.NewServer(fake)
	client := newClient(server.URL)
	ctx := context.Background()
	session, err := client.Authenticate(ctx, "appareil")
	if err != nil {
		t.Fatal(err)
	}
	for _, id := range []string{"sans_code", "illisible", "panne"} {
		if code, err := client.RPC(ctx, session, id, nil, nil); err == nil {
			t.Errorf("%s : code %q sans erreur", id, code)
		}
	}
	var profile struct{ Level int }
	if _, err := client.RPC(ctx, session, "rpc_get_profile", nil, &profile); err == nil {
		t.Error("sortie de type inattendu acceptée")
	}
	if _, err := client.RPC(ctx, session, "x", func() {}, nil); err == nil {
		t.Error("entrée impossible à sérialiser acceptée")
	}
	canceled, cancel := context.WithCancel(ctx)
	cancel()
	_, _ = client.RPC(canceled, session, "interrompu", nil, nil)
	server.Close()
	_, _ = client.RPC(ctx, session, "injoignable", nil, nil)
	if _, err := client.Authenticate(ctx, "autre"); err == nil {
		t.Error("authentification sans serveur réussie")
	}

	stats := byOp(client.Recorder.Snapshot(time.Second))
	for op, code := range map[string]string{
		"sans_code": codeTransport, "illisible": codeTransport, "panne": "HTTP_500",
		"rpc_get_profile": codeTransport, "injoignable": codeTransport,
	} {
		if s := stats[op]; s.Codes[code] != 1 || s.Failures != 1 {
			t.Errorf("%s : %+v, attendu %s", op, s, code)
		}
	}
	if _, found := stats["interrompu"]; found {
		t.Error("un appel interrompu par l'arrêt du test est compté")
	}
}

func byOp(stats []OpStats) map[string]OpStats {
	out := map[string]OpStats{}
	for _, s := range stats {
		out[s.Op] = s
	}
	return out
}
