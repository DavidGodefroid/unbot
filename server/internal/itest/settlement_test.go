//go:build integration

package itest

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"strings"
	"sync"
	"testing"
	"time"
)

// B4, scénario de la relecture de bout en bout : terminée, terminée, abandonnée,
// terminée… Une rencontre délivrée qui n'est pas complétée termine la série : « wave » et
// le multiplicateur repartent de 1 après chaque abandon.
func TestAbandonedEncounterEndsTheStreakEndToEnd(t *testing.T) {
	session := login(t, "abandon")
	streakKills := 0
	play := func(wantWave float64) {
		t.Helper()
		e := request(t, session, "")
		s, points := honest(e, streakKills)
		out := complete(t, session, s)
		streakKills += len(e.robots)
		if e.out["wave"] != wantWave || out["points"] != float64(points) || out["multiplier"] != float64(10+streakKills)/10 {
			t.Fatalf("vague %v (attendu %v), réponse %v ; attendu %d points et une série de %d robots", e.out["wave"], wantWave, out, points, streakKills)
		}
	}
	play(1)
	play(2)
	for round := range 3 {
		abandoned := request(t, session, "")
		if abandoned.out["wave"] != 3.0 {
			t.Fatalf("tour %d : troisième groupe en vague %v", round, abandoned.out["wave"])
		}
		// Le client ne complète pas : il ne déclare ni mort ni résumé, et redemande.
		streakKills = 0
		play(1)
		row := sqlExec(t, `SELECT status, result IS NULL FROM encounters WHERE id = '`+abandoned.id+`'`)
		open := sqlExec(t, `SELECT count(*) FROM encounters WHERE user_id = '`+session.UserID+`' AND status = 'issued'`)
		if row != "expired|t" || open != "0" {
			t.Fatalf("tour %d : rencontre abandonnée %q, %s rencontre(s) en cours", round, row, open)
		}
		// La rencontre abandonnée ne se complète plus.
		late, _ := honest(abandoned, 0)
		xp := call(t, session, "rpc_get_profile", "")["xp"]
		if code := errorCode(complete(t, session, late)); code != "EXPIRED" || call(t, session, "rpc_get_profile", "")["xp"] != xp {
			t.Fatalf("tour %d : complétion d'une rencontre abandonnée, code %q", round, code)
		}
		play(2)
	}
	// La meilleure série est celle d'avant le premier abandon ou d'une des suivantes, pas leur somme.
	profile := call(t, session, "rpc_get_profile", "")
	if best, xp := profile["best_streak"].(float64), profile["xp"].(float64); best <= 0 || best >= xp {
		t.Errorf("meilleure série %v pour %v points d'expérience : la série n'est pas retombée", best, xp)
	}
}

// post envoie un RPC et abandonne la requête après timeout, comme un client qui perd sa
// connexion. Rend le corps du module, vide si la requête a été coupée.
func post(session *Session, id, payload string, timeout time.Duration) string {
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	defer cancel()
	body, _ := json.Marshal(payload)
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, nakama.BaseURL+"/v2/rpc/"+id, bytes.NewReader(body))
	if err != nil {
		return ""
	}
	req.Header.Set("Content-Type", "application/json")
	req.Header.Set("Authorization", session.bearer)
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		return ""
	}
	defer func() { _ = resp.Body.Close() }()
	var wrapped struct {
		Payload string `json:"payload"`
	}
	if json.NewDecoder(resp.Body).Decode(&wrapped) != nil {
		return ""
	}
	return wrapped.Payload
}

// B1 : une coupure du client pendant rpc_complete_encounter ne perd ni ne double le
// crédit. 240 comptes ; la requête de chacun est abandonnée après 0,4 à 10 ms, puis
// rejouée. Chaque rencontre finit « completed » avec son résultat, chaque profil a
// exactement les points de sa rencontre, chaque ligne de classement aussi.
func TestInterruptedCompletionIsNeitherLostNorDoubledEndToEnd(t *testing.T) {
	const accounts = 240
	type player struct {
		session *Session
		e       issued
		payload string
		points  int
		cut     bool
		replay  string
	}
	players := make([]*player, accounts)
	parallel := func(work func(i int, p *player)) {
		var wg sync.WaitGroup
		slots := make(chan struct{}, 12)
		for i := range players {
			slots <- struct{}{}
			wg.Go(func() {
				defer func() { <-slots }()
				work(i, players[i])
			})
		}
		wg.Wait()
	}
	for i := range players {
		players[i] = &player{}
	}
	parallel(func(i int, p *player) {
		session, err := nakama.Authenticate(fmt.Sprintf("unbot-itest-coupure-%d-%d", i, time.Now().UnixNano()))
		if err != nil {
			t.Error(err)
			return
		}
		p.session = session
		status, body, err := nakama.RPC(session, "rpc_request_encounter", `{"playable_area_m2":12,"device_tier":"A"}`)
		var out struct {
			EncounterID string `json:"encounter_id"`
			Robots      json.RawMessage
		}
		if err != nil || status != http.StatusOK || json.Unmarshal([]byte(body), &out) != nil || out.EncounterID == "" {
			t.Errorf("rpc_request_encounter : %d, %v, %s", status, err, body)
			return
		}
		p.e.id = out.EncounterID
		_ = json.Unmarshal(out.Robots, &p.e.robots)
		s, points := honest(p.e, 0)
		data, _ := json.Marshal(s)
		p.payload, p.points = string(data), points
	})
	if t.Failed() {
		t.FailNow()
	}
	ids := make([]string, accounts)
	users := make([]string, accounts)
	for i, p := range players {
		ids[i], users[i] = "'"+p.e.id+"'", "'"+p.session.UserID+"'"
	}
	idList, userList := strings.Join(ids, ","), strings.Join(users, ",")
	// Le temps écoulé depuis l'émission ne doit pas gêner : dix minutes pour toutes.
	sqlExec(t, `UPDATE encounters SET issued_at = issued_at - interval '10 minutes' WHERE id IN (`+idList+`)`)
	// La coupure, à des délais variés, puis le rejeu.
	parallel(func(i int, p *player) {
		timeout := 400*time.Microsecond + time.Duration(i)*40*time.Microsecond
		p.cut = post(p.session, "rpc_complete_encounter", p.payload, timeout) == ""
		p.replay = post(p.session, "rpc_complete_encounter", p.payload, 30*time.Second)
	})
	cut, replayed, already := 0, 0, 0
	for i, p := range players {
		switch {
		case strings.Contains(p.replay, fmt.Sprintf(`"points":%d,`, p.points)):
			replayed++
		case strings.Contains(p.replay, "ALREADY_COMPLETED"):
			already++
		default:
			t.Errorf("compte n° %d : rejeu %q", i, p.replay)
		}
		if p.cut {
			cut++
		}
	}
	t.Logf("%d comptes : %d requêtes coupées ; rejeu : %d sorties d'origine, %d ALREADY_COMPLETED", accounts, cut, replayed, already)
	if cut < accounts/2 {
		t.Errorf("%d requêtes coupées sur %d : le test ne reproduit pas la coupure", cut, accounts)
	}
	// Le travail d'une requête coupée continue côté serveur : attendre qu'il soit fini.
	settled := func() error {
		left, err := pg.SQL(`SELECT count(*) FROM encounters WHERE id IN (` + idList + `)
			AND (status <> 'completed' OR result IS NULL OR result ? 'boards_pending' OR result ? 'cell_pending')`)
		if err == nil && left != "0" {
			err = fmt.Errorf("%s rencontre(s) pas encore terminée(s) avec leur résultat et leurs écritures dérivées", left)
		}
		return err
	}
	if err := WaitFor(30*time.Second, settled); err != nil {
		t.Fatal(err)
	}
	// Aucun crédit perdu, aucun doublé : résultat, profil et classements disent tous les
	// points de la rencontre, calculés ici.
	expected := make([]string, accounts)
	for i, p := range players {
		expected[i] = fmt.Sprintf("('%s'::uuid, '%s'::uuid, %d, %d)", p.session.UserID, p.e.id, p.points, len(p.e.robots))
	}
	wrong := sqlExec(t, `WITH expected (user_id, encounter_id, points, kills) AS (VALUES `+strings.Join(expected, ",")+`)
		SELECT count(*) FROM expected x
		LEFT JOIN encounters e ON e.id = x.encounter_id
		LEFT JOIN storage s ON s.user_id = x.user_id AND s.collection = 'profile'
		LEFT JOIN leaderboard_record w ON w.owner_id = x.user_id AND w.leaderboard_id = 'weekly'
		LEFT JOIN leaderboard_record b ON b.owner_id = x.user_id AND b.leaderboard_id = 'best_streak'
		WHERE (e.result->'output'->>'points')::bigint IS DISTINCT FROM x.points
		   OR (s.value->>'xp')::bigint IS DISTINCT FROM x.points
		   OR (s.value->>'total_kills')::bigint IS DISTINCT FROM x.kills
		   OR (s.value->'streak'->>'kills')::bigint IS DISTINCT FROM x.kills
		   OR jsonb_array_length(s.value->'settled') IS DISTINCT FROM 1
		   OR w.score IS DISTINCT FROM x.points OR b.score IS DISTINCT FROM x.points`)
	lines := sqlExec(t, `SELECT count(*) FROM leaderboard_record WHERE owner_id IN (`+userList+`)`)
	if wrong != "0" || lines != fmt.Sprint(2*accounts) {
		t.Errorf("%s compte(s) dont le résultat, le profil ou les classements ne valent pas les points de la rencontre ; %s lignes de classement, attendu %d",
			wrong, lines, 2*accounts)
	}
}
