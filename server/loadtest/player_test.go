package loadtest

import (
	"context"
	"math/rand/v2"
	"net/http/httptest"
	"strings"
	"testing"
	"time"
)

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
