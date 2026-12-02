package loadtest

import (
	"context"
	"encoding/base64"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync"
	"testing"
	"time"
)

// fakeNakama imite l'API HTTP de Nakama et le module : authentification par appareil et
// rafraîchissement de session (jetons JWT dont seule l'échéance compte), puis RPC dont
// l'entrée arrive en chaîne JSON et la sortie repart dans « payload ». Comme le serveur
// (ADR 0005), une demande de rencontre redélivre la rencontre ouverte tant que son
// résumé n'est pas arrivé.
type fakeNakama struct {
	mu        sync.Mutex
	calls     []string          // RPC reçus, dans l'ordre
	summaries []Summary         // résumés reçus par rpc_complete_encounter
	replies   map[string]string // sortie forcée par RPC (sinon une sortie valide) ; "500" : statut 500
	requests  int               // rpc_request_encounter reçus
	limited   int               // les « limited » premières demandes sont RATE_LIMITED
	failing   map[string]int    // nombre d'appels suivants de ce RPC qui rendent un 500
	open      string            // rencontre délivrée dont le résumé n'est pas arrivé
	issued    int               // rencontres créées
	ttl       time.Duration     // durée des jetons de session ; 0 : une heure
	tokens    map[string]bool   // jetons de session valides
	refreshes map[string]string // jeton de rafraîchissement valide -> appareil
	sessions  int               // sessions ouvertes (authentification ou rafraîchissement)
	renewed   int               // rafraîchissements acceptés
}

// session ouvre une session pour l'appareil device et rend la réponse de Nakama.
func (f *fakeNakama) session(device string) string {
	if f.tokens == nil {
		f.tokens, f.refreshes = map[string]bool{}, map[string]string{}
	}
	f.sessions++
	ttl := f.ttl
	if ttl == 0 {
		ttl = time.Hour
	}
	claims := base64.RawURLEncoding.EncodeToString(fmt.Appendf(nil, `{"exp":%d,"n":%d}`, time.Now().Add(ttl).Unix(), f.sessions))
	token, refresh := "h."+claims+".s", fmt.Sprintf("rafraichir-%d", f.sessions)
	f.tokens[token], f.refreshes[refresh] = true, device
	out, _ := json.Marshal(map[string]any{"created": true, "token": token, "refresh_token": refresh})
	return string(out)
}

// revoke invalide tous les jetons de session, et ceux de rafraîchissement si all.
func (f *fakeNakama) revoke(all bool) {
	f.mu.Lock()
	defer f.mu.Unlock()
	clear(f.tokens)
	if all {
		clear(f.refreshes)
	}
}

func (f *fakeNakama) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	body, _ := io.ReadAll(r.Body)
	f.mu.Lock()
	defer f.mu.Unlock()
	switch r.URL.Path {
	case "/v2/account/authenticate/device", "/v2/account/session/refresh":
		user, _, ok := r.BasicAuth()
		var in struct{ ID, Token string }
		_ = json.Unmarshal(body, &in)
		device, known := f.refreshes[in.Token]
		if r.URL.Path == "/v2/account/authenticate/device" {
			device, known = in.ID, r.URL.Query().Get("create") == "true" && !strings.HasSuffix(in.ID, "refus")
		} else if known {
			f.renewed++
		}
		if !ok || user != "cle" || !known {
			w.WriteHeader(http.StatusUnauthorized)
			return
		}
		_, _ = io.WriteString(w, f.session(device))
		return
	}
	id, found := strings.CutPrefix(r.URL.Path, "/v2/rpc/")
	token, _ := strings.CutPrefix(r.Header.Get("Authorization"), "Bearer ")
	if !found || !f.tokens[token] {
		w.WriteHeader(http.StatusUnauthorized)
		return
	}
	var payload string
	if json.Unmarshal(body, &payload) != nil {
		w.WriteHeader(http.StatusBadRequest)
		return
	}
	f.calls = append(f.calls, id)
	if f.failing[id] > 0 {
		f.failing[id]--
		w.WriteHeader(http.StatusInternalServerError)
		return
	}
	out := `{"api_version":"1.0"}`
	switch id {
	case "rpc_request_encounter":
		f.requests++
		if f.open == "" {
			f.issued++
			f.open = fmt.Sprintf("e%d", f.issued)
		}
		out = `{"api_version":"1.0","encounter_id":"` + f.open + `","robots":[{"robot_id":1,"type":"SCOUT"},{"robot_id":2,"type":"BRUTE"}]}`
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
		if s.EncounterID == f.open {
			f.open = ""
		}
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
	return &Client{BaseURL: url, ServerKey: "cle", HTTP: &http.Client{Timeout: 5 * time.Second}, Recorder: NewRecorder(), RetryDelay: time.Millisecond}
}

// Codes enregistrés : erreur sans code, sortie illisible, statut 500 (retenté une fois),
// serveur injoignable (retenté une fois), et appel interrompu par l'arrêt du test (non
// compté).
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
	for op, want := range map[string]struct {
		code  string
		calls int
	}{
		"sans_code": {codeTransport, 1}, "illisible": {codeTransport, 1}, "panne": {"HTTP_500", 2},
		"rpc_get_profile": {codeTransport, 1}, "injoignable": {codeTransport, 2},
	} {
		if s := stats[op]; s.Codes[want.code] != want.calls || s.Failures != want.calls {
			t.Errorf("%s : %+v, attendu %d × %s", op, s, want.calls, want.code)
		}
	}
	if _, found := stats["interrompu"]; found {
		t.Error("un appel interrompu par l'arrêt du test est compté")
	}
}

// Comme RpcBackend : une panne d'un RPC idempotent est retentée une fois ; un RPC non
// idempotent ou une deuxième panne ne le sont pas.
func TestClientRetriesIdempotentCallsOnce(t *testing.T) {
	fake := &fakeNakama{failing: map[string]int{"rpc_get_profile": 1, "rpc_enter_cell": 2, "rpc_join_squad": 1}}
	server := httptest.NewServer(fake)
	defer server.Close()
	client := newClient(server.URL)
	ctx := context.Background()
	session, _ := client.Authenticate(ctx, "appareil")
	if _, err := client.RPC(ctx, session, "rpc_get_profile", nil, nil); err != nil {
		t.Errorf("panne passagère non retentée : %v", err)
	}
	for _, id := range []string{"rpc_enter_cell", "rpc_join_squad"} {
		if _, err := client.RPC(ctx, session, id, nil, nil); err == nil {
			t.Errorf("%s : réussi", id)
		}
	}
	want := "rpc_get_profile rpc_get_profile rpc_enter_cell rpc_enter_cell rpc_join_squad"
	if got := strings.Join(fake.calls, " "); got != want {
		t.Errorf("appels : %s\nattendu : %s", got, want)
	}
	if s := byOp(client.Recorder.Snapshot(time.Second))["rpc_get_profile"]; s.Codes["HTTP_500"] != 1 || s.Codes[codeOK] != 1 {
		t.Errorf("tentatives non enregistrées : %+v", s)
	}
}

// Le jeton de session est rafraîchi avant d'expirer (moins de 5 min, comme le SDK) par la
// route de rafraîchissement ; si le jeton de rafraîchissement est refusé, le joueur se
// réauthentifie par son appareil. Un 401 sur un RPC renouvelle la session et refait l'appel.
func TestClientRenewsSession(t *testing.T) {
	fake := &fakeNakama{ttl: 4 * time.Minute}
	server := httptest.NewServer(fake)
	defer server.Close()
	client := newClient(server.URL)
	ctx := context.Background()
	session, err := client.Authenticate(ctx, "appareil")
	if err != nil {
		t.Fatal(err)
	}
	first := session.token
	if _, err := client.RPC(ctx, session, "rpc_get_profile", nil, nil); err != nil || fake.renewed != 1 || session.token == first {
		t.Fatalf("pas de rafraîchissement avant l'échéance : %v, %d", err, fake.renewed)
	}
	fake.ttl = time.Hour
	fake.revoke(true) // jeton de rafraîchissement échu : réauthentification
	client.Now = func() time.Time { return time.Now().Add(time.Hour) }
	if _, err := client.RPC(ctx, session, "rpc_get_profile", nil, nil); err != nil || fake.sessions != 3 {
		t.Fatalf("pas de réauthentification : %v, %d sessions", err, fake.sessions)
	}
	client.Now = nil
	fake.revoke(false) // jeton de session refusé : 401, rafraîchissement, même appel
	if _, err := client.RPC(ctx, session, "rpc_enter_cell", nil, nil); err != nil || fake.renewed != 2 {
		t.Fatalf("401 non rattrapé : %v, %d rafraîchissements", err, fake.renewed)
	}
	stats := byOp(client.Recorder.Snapshot(time.Second))
	// Le refus d'un jeton de rafraîchissement échu est attendu : pas un échec du serveur.
	if stats["session_refresh"].Codes[codeOK] != 2 || stats["session_refresh"].Codes["HTTP_401"] != 1 || stats["session_refresh"].Failures != 0 ||
		stats["authenticate"].Codes[codeOK] != 2 || stats["rpc_enter_cell"].Codes["HTTP_401"] != 1 || stats["rpc_enter_cell"].Codes[codeOK] != 1 {
		t.Errorf("opérations : %+v", stats)
	}
	if _, err := tokenExpiry("h.pas-du-base64!.s"); err == nil {
		t.Error("jeton illisible accepté")
	}
}

func byOp(stats []OpStats) map[string]OpStats {
	out := map[string]OpStats{}
	for _, s := range stats {
		out[s.Op] = s
	}
	return out
}
