//go:build integration

package itest

import (
	"encoding/base64"
	"encoding/json"
	"fmt"
	"net/http"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"
)

// Le harnais tourne avec les réglages de connexions de docker-compose.yml, pas avec des
// valeurs qui masqueraient une saturation : PostgreSQL au même max_connections, Nakama
// limité à nettement moins, et des jetons de session d'une heure.
func TestHarnessRunsWithTheComposeSettings(t *testing.T) {
	value := func(name string) int {
		text, err := ComposeDefault(name)
		number, convErr := strconv.Atoi(text)
		if err != nil || convErr != nil {
			t.Fatalf("%s dans docker-compose.yml : %q, %v, %v", name, text, err, convErr)
		}
		return number
	}
	maxConnections, openConns, idleConns := value("POSTGRES_MAX_CONNECTIONS"), value("NAKAMA_DB_MAX_OPEN_CONNS"), value("NAKAMA_DB_MAX_IDLE_CONNS")
	// « Nettement inférieur » : Nakama laisse au moins un quart des connexions aux autres.
	if openConns*4 > maxConnections*3 || idleConns > openConns || openConns < 10 {
		t.Errorf("Nakama peut ouvrir %d connexions (%d au repos) sur les %d de PostgreSQL", openConns, idleConns, maxConnections)
	}
	if got := sqlExec(t, `SHOW max_connections`); got != strconv.Itoa(maxConnections) {
		t.Errorf("max_connections du PostgreSQL de test : %s, docker-compose.yml : %d", got, maxConnections)
	}
	args, err := Docker(nil, "inspect", "-f", "{{join .Args \" \"}}", nakama.Container)
	if err != nil {
		t.Fatal(err)
	}
	for option, name := range map[string]string{
		"--database.max_open_conns": "NAKAMA_DB_MAX_OPEN_CONNS", "--database.max_idle_conns": "NAKAMA_DB_MAX_IDLE_CONNS",
		"--session.token_expiry_sec": "NAKAMA_SESSION_TOKEN_EXPIRY_SEC", "--session.refresh_token_expiry_sec": "NAKAMA_REFRESH_TOKEN_EXPIRY_SEC",
		"--shutdown_grace_sec": "NAKAMA_SHUTDOWN_GRACE_SEC",
	} {
		if want := fmt.Sprintf("%s %d", option, value(name)); !strings.Contains(args+" ", want+" ") {
			t.Errorf("Nakama de test lancé sans %q : %s", want, args)
		}
	}
	if token, refresh := value("NAKAMA_SESSION_TOKEN_EXPIRY_SEC"), value("NAKAMA_REFRESH_TOKEN_EXPIRY_SEC"); token != 3600 || refresh < token {
		t.Errorf("jeton de session de %d s, de rafraîchissement de %d s ; attendu une heure, et un rafraîchissement plus long", token, refresh)
	}
	if _, err := ComposeDefault("UNBOT_VARIABLE_ABSENTE"); err == nil {
		t.Error("variable absente de docker-compose.yml lue sans erreur")
	}
	// Le jeton émis vaut bien une heure : Nakama rend sa durée dans le jeton lui-même.
	session := login(t, "jeton")
	parts := strings.Split(strings.TrimPrefix(session.bearer, "Bearer "), ".")
	if len(parts) != 3 {
		t.Fatalf("jeton de session mal formé")
	}
	claims, err := base64.RawURLEncoding.DecodeString(parts[1])
	if err != nil {
		t.Fatal(err)
	}
	var payload struct {
		Expiry int64 `json:"exp"`
	}
	if err := json.Unmarshal(claims, &payload); err != nil {
		t.Fatal(err)
	}
	if left := time.Until(time.Unix(payload.Expiry, 0)); left < 59*time.Minute || left > 61*time.Minute {
		t.Errorf("le jeton de session expire dans %v, attendu une heure", left.Round(time.Second))
	}
}

// Charge courte : 50 comptes enchaînent tous les RPC pendant 30 s, avec les réglages de
// connexions de docker-compose.yml. Aucune réponse HTTP 500 (avant, « too many clients »
// quand Nakama prenait les 100 connexions de PostgreSQL), aucune erreur hors contrat, et
// les connexions ouvertes restent sous la limite de PostgreSQL.
func TestShortLoadHasNoServerErrorEndToEnd(t *testing.T) {
	awayFromBoundary()
	const duration = 30 * time.Second
	members := crowd(t, "charge", 50)
	maxConnections, _ := ComposeDefault("POSTGRES_MAX_CONNECTIONS")
	limit, _ := strconv.Atoi(maxConnections)
	deadline := time.Now().Add(duration)
	var calls, completions, limited atomic.Int64
	var mu sync.Mutex
	failures := map[string]int{}
	fail := func(what string) {
		mu.Lock()
		failures[what]++
		mu.Unlock()
	}
	// do appelle un RPC et rend son corps ; tout statut autre que 200 est un échec.
	do := func(m *member, id, payload string) string {
		calls.Add(1)
		status, body, err := nakama.RPC(m.session, id, payload)
		if err != nil || status != http.StatusOK {
			fail(fmt.Sprintf("%s : statut %d, %v, %.120s", id, status, err, body))
			return ""
		}
		switch {
		case strings.Contains(body, `"code":"RATE_LIMITED"`) && id == "rpc_request_encounter":
			limited.Add(1) // réponse du contrat : 30 rencontres par heure et par compte
		case strings.Contains(body, `"error"`):
			fail(fmt.Sprintf("%s : %.120s", id, body))
		}
		return body
	}
	// Connexions ouvertes sur PostgreSQL, relevées pendant la charge.
	peak, sampling := 0, make(chan struct{})
	var sampler sync.WaitGroup
	sampler.Go(func() {
		for {
			if count, err := pg.SQL(`SELECT count(*) FROM pg_stat_activity WHERE datname = 'nakama'`); err == nil {
				n, _ := strconv.Atoi(count)
				peak = max(peak, n)
			} else {
				fail("lecture de pg_stat_activity : " + err.Error())
			}
			select {
			case <-sampling:
				return
			case <-time.After(time.Second):
			}
		}
	})
	each(members, len(members), func(i int, m *member) {
		for round := 0; time.Now().Before(deadline); round++ {
			// Un tour par seconde au plus : 30 tours, sous la limite de 30 rencontres par heure.
			if wait := time.Until(deadline.Add(-duration).Add(time.Duration(round) * time.Second)); wait > 0 {
				time.Sleep(wait)
			}
			do(m, "rpc_get_profile", "")
			do(m, "rpc_enter_cell", `{"cell":"`+sampleCell+`"}`)
			e, ok := parseIssued(do(m, "rpc_request_encounter", `{"cell":"`+sampleCell+`","playable_area_m2":12,"device_tier":"A"}`))
			if !ok {
				continue
			}
			do(m, "rpc_get_leaderboard", `{"kind":"`+[]string{"WEEKLY", "BEST_STREAK"}[(i+round)%2]+`"}`)
			do(m, "rpc_export_data", "")
			// Le combat dure ce que son résumé déclare : le serveur refuse une durée
			// supérieure au temps écoulé depuis la délivrance.
			summary, _ := honest(e, 0)
			summary.Kills, summary.ShotsFired = summary.Kills[:1], (robotHealth[e.robots[0].Type]+39)/40
			_, fireMs := limits(issued{robots: e.robots[:1]})
			summary.DurationMs, summary.Kills[0].AtMs = fireMs, fireMs
			time.Sleep(time.Duration(fireMs+100) * time.Millisecond)
			data, _ := json.Marshal(summary)
			if strings.Contains(do(m, "rpc_complete_encounter", string(data)), `"points"`) {
				completions.Add(1)
			}
		}
	})
	close(sampling)
	sampler.Wait()
	t.Logf("%d appels en %v par %d comptes, %d rencontres terminées, %d demandes limitées, %d connexions ouvertes au plus (limite %d)",
		calls.Load(), duration, len(members), completions.Load(), limited.Load(), peak, limit)
	for what, count := range failures {
		t.Errorf("%d fois : %s", count, what)
	}
	if calls.Load() < 2000 || completions.Load() < 200 {
		t.Errorf("charge trop faible pour conclure : %d appels, %d rencontres terminées", calls.Load(), completions.Load())
	}
	if peak >= limit || peak == 0 {
		t.Errorf("%d connexions ouvertes sur PostgreSQL pour une limite de %d", peak, limit)
	}
	if logs := nakama.Logs(); strings.Contains(logs, "too many clients") || strings.Contains(logs, "remaining connection slots") {
		t.Error("le journal de Nakama porte un refus de connexion de PostgreSQL")
	}
	// Tout ce qui a été crédité est projeté : expérience, classement et copie concordent.
	drained(t, members)
	audit(t, members, "ignored", func(*member) string { return "0" },
		`xp IS DISTINCT FROM completed_points OR copy_xp IS DISTINCT FROM xp OR (completed_points > 0 AND weekly IS DISTINCT FROM completed_points) OR not_completed <> 0`)
	// Ces 50 comptes ont une trentaine de rencontres chacun : laissés là, ils occuperaient
	// seuls la première page des classements, que les tests suivants lisent. Ils sont
	// supprimés comme le ferait le client, et rien n'en reste.
	each(members, 8, func(i int, m *member) {
		if err := nakama.DeleteAccount(m.session); err != nil {
			t.Errorf("suppression du compte n° %d : %v", i, err)
		}
	})
	if left := leftovers(t, users(members)); left != noLeftovers {
		t.Errorf("après la suppression des comptes de la charge : %q", left)
	}
}
