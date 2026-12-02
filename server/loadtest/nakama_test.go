package loadtest

import (
	"context"
	"encoding/json"
	"io"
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
