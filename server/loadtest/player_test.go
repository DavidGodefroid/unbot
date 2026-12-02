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

// play fait jouer un joueur contre fake jusqu'à la n-ième attente, et rend ses appels
// (sans les changements de cellule, tirés au hasard), ses attentes et son client.
func play(t *testing.T, fake *fakeNakama, seed uint64, n int) (string, []time.Duration, *Client) {
	t.Helper()
	server := httptest.NewServer(fake)
	defer server.Close()
	_, game := loadGame(t)
	sleep, waits := stopAfter(n)
	client := newClient(server.URL)
	p := &Player{Client: client, Game: game, DeviceID: "appareil", RNG: rand.New(rand.NewPCG(seed, seed)),
		Behavior: Behavior{Cells: []string{"891f1d48a37ffff"}, DeathRate: 0, Sleep: sleep}}
	p.Run(context.Background())
	if len(fake.calls) < 2 || fake.calls[1] != "rpc_enter_cell" {
		t.Errorf("le joueur n'entre pas dans sa cellule après le profil : %v", fake.calls)
	}
	var calls []string
	for _, call := range fake.calls {
		if call != "rpc_enter_cell" {
			calls = append(calls, call)
		}
	}
	return strings.Join(calls, " "), *waits, client
}

// Un joueur suit le parcours d'un vrai joueur : connexion, profil (une seule fois, au
// démarrage de l'appli), cellule, puis des groupes (demande, combat, résumé, pause), et
// les classements un groupe sur trois.
func TestPlayerPlaysLikeARealPlayer(t *testing.T) {
	fake := &fakeNakama{}
	calls, waits, client := play(t, fake, 3, 6) // trois groupes : combat puis pause pour chacun
	want := "rpc_get_profile rpc_request_encounter rpc_complete_encounter " +
		"rpc_request_encounter rpc_complete_encounter " +
		"rpc_request_encounter rpc_complete_encounter rpc_get_leaderboard"
	if calls != want {
		t.Errorf("appels :\n%s\nattendu :\n%s", calls, want)
	}
	if len(fake.summaries) != 3 || fake.summaries[0].EncounterID != "e1" || fake.summaries[2].EncounterID != "e3" || len(fake.summaries[0].Kills) != 2 {
		t.Fatalf("résumés : %+v", fake.summaries)
	}
	// Le combat dure ce que dit le résumé, la pause suit les réglages.
	_, game := loadGame(t)
	if waits[0] != time.Duration(fake.summaries[0].DurationMs)*time.Millisecond {
		t.Errorf("combat de %v pour un résumé de %d ms", waits[0], fake.summaries[0].DurationMs)
	}
	if d := waits[1]; d < game.groupDelay[0] || d > game.groupDelay[1] {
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
	_, waits, client := play(t, fake, 1, 3) // limite, combat, pause
	_, game := loadGame(t)
	if want := time.Hour / time.Duration(game.perHour); waits[0] != want {
		t.Errorf("attente de %v après RATE_LIMITED, attendu %v", waits[0], want)
	}
	stats := byOp(client.Recorder.Snapshot(time.Second))
	if s := stats["rpc_request_encounter"]; s.Codes["RATE_LIMITED"] != 1 || s.Failures != 0 {
		t.Errorf("demandes : %+v", s)
	}
	if s := stats["rpc_complete_encounter"]; s.Failures != 1 || client.Recorder.encounter.Implausible != 1 {
		t.Errorf("résumé rejeté : %+v, %+v", s, client.Recorder.encounter)
	}
}

// Panne de rpc_request_encounter (après la nouvelle tentative) : le joueur joue un groupe
// local, comme le vrai client : un combat puis la pause entre deux groupes, pas l'attente
// de la limite horaire. Puis il redemande au serveur.
func TestPlayerPlaysLocalGroupWhenServerFails(t *testing.T) {
	fake := &fakeNakama{failing: map[string]int{"rpc_request_encounter": 2}}
	calls, waits, client := play(t, fake, 5, 2) // groupe local, puis combat d'une rencontre
	_, game := loadGame(t)
	// Un groupe local d'un robot : 30 s de combat au moins, 15 s au plus, plus la pause.
	if d := waits[0]; d < 30*time.Second+game.groupDelay[0] || d > 30*time.Second+game.groupDelay[1] {
		t.Errorf("groupe local de %v", d)
	}
	if want := "rpc_get_profile rpc_request_encounter rpc_request_encounter rpc_request_encounter"; calls != want {
		t.Errorf("appels :\n%s\nattendu :\n%s", calls, want)
	}
	if e := client.Recorder.encounter; e != (Encounters{Issued: 1, Local: 1}) {
		t.Errorf("rencontres %+v", e)
	}
}

// Résumé sans réponse (panne malgré la nouvelle tentative) : le serveur redélivre la
// rencontre à la demande suivante ; le joueur renvoie le résumé, sans rejouer le combat,
// puis redemande et reçoit une nouvelle rencontre. La redélivrance n'est pas comptée
// comme une rencontre délivrée.
func TestPlayerReplaysSummaryOnRedelivery(t *testing.T) {
	fake := &fakeNakama{failing: map[string]int{"rpc_complete_encounter": 2}}
	calls, waits, client := play(t, fake, 7, 3) // combat de e1, pause, combat de e2
	want := "rpc_get_profile rpc_request_encounter rpc_complete_encounter rpc_complete_encounter " +
		"rpc_request_encounter rpc_complete_encounter rpc_request_encounter"
	if calls != want {
		t.Errorf("appels :\n%s\nattendu :\n%s", calls, want)
	}
	if len(fake.summaries) != 1 || fake.summaries[0].EncounterID != "e1" || fake.issued != 2 || len(waits) != 3 {
		t.Errorf("résumés %+v, rencontres créées %d, attentes %v", fake.summaries, fake.issued, waits)
	}
	if e := client.Recorder.encounter; e != (Encounters{Issued: 2, Redelivered: 1, Completed: 1}) {
		t.Errorf("rencontres %+v", e)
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
