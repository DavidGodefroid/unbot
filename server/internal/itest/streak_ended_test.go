//go:build integration

package itest

import (
	"encoding/json"
	"fmt"
	"testing"
)

// ask demande une rencontre avec l'entrée donnée et la vieillit de dix minutes, comme request.
func ask(t *testing.T, session *Session, payload string) issued {
	t.Helper()
	out := call(t, session, "rpc_request_encounter", payload)
	e := issued{out: out}
	e.id, _ = out["encounter_id"].(string)
	raw, _ := json.Marshal(out["robots"])
	if err := json.Unmarshal(raw, &e.robots); err != nil || e.id == "" || len(e.robots) < 2 {
		t.Fatalf("rpc_request_encounter(%s) : %v (%v)", payload, out, err)
	}
	sqlExec(t, `UPDATE encounters SET issued_at = issued_at - interval '10 minutes' WHERE id = '`+e.id+`' AND issued_at > now() - interval '5 minutes'`)
	return e
}

// ADR 0006, de bout en bout. Une série est en cours (deux groupes détruits). Le joueur
// meurt hors connexion ; à son retour, le client envoie streak_ended.
//
//   - redélivrance : le champ est sans effet, la rencontre en cours se termine dans la série ;
//   - demande suivante avec streak_ended : vague 1, résumé compté au multiplicateur 1,
//     best_streak conservé ;
//   - champ absent ensuite : comportement inchangé, la nouvelle série continue en vague 2 ;
//   - valeur non booléenne : INVALID_ARGUMENT.
func TestStreakEndedEndToEnd(t *testing.T) {
	session := crowd(t, "mort-hors-connexion", 1)[0].session
	const ended = `{"playable_area_m2":12,"device_tier":"A","streak_ended":true}`
	first := ask(t, session, smallRoom)
	s1, p1 := honest(first, 0)
	if out := complete(t, session, s1); out["points"] != float64(p1) {
		t.Fatalf("première rencontre : %v, attendu %d points", out, p1)
	}
	kills := len(first.robots)
	second := ask(t, session, smallRoom)
	if second.out["wave"] != float64(2) {
		t.Fatalf("deuxième rencontre : %v", second.out)
	}
	// Redélivrance avec streak_ended : même rencontre, série intacte.
	if again := ask(t, session, ended); again.id != second.id || again.out["wave"] != float64(2) {
		t.Fatalf("redélivrance avec streak_ended : %v, attendu la rencontre %s en vague 2", again.out, second.id)
	}
	s2, p2 := honest(second, kills)
	out := complete(t, session, s2)
	if out["points"] != float64(p2) || out["streak_score"] != float64(p1+p2) || out["multiplier"] == float64(1) {
		t.Fatalf("rencontre redélivrée, terminée dans la série : %v, attendu %d points et une série à %d", out, p2, p1+p2)
	}
	best := p1 + p2
	// Demande suivante : la série se termine avant la composition.
	third := ask(t, session, ended)
	if third.id == second.id || third.out["wave"] != float64(1) {
		t.Fatalf("demande avec streak_ended : %v, attendu une nouvelle rencontre en vague 1", third.out)
	}
	if state := sqlExec(t, `SELECT concat_ws(' ', streak_kills, streak_score, streak_groups, loaned_weapons::text, best_streak, xp) FROM player_state WHERE user_id = '`+session.UserID+`'`); state != fmt.Sprintf("0 0 0 [] %d %d", best, best) {
		t.Errorf("état après la demande : %q, attendu la série à zéro, le record et l'expérience à %d", state, best)
	}
	s3, p3 := honest(third, 0) // multiplicateur 1 au premier robot
	out = complete(t, session, s3)
	if out["points"] != float64(p3) || out["streak_score"] != float64(p3) || out["xp_total"] != float64(best+p3) {
		t.Fatalf("résumé après la fin de série : %v, attendu %d points comptés depuis le multiplicateur 1", out, p3)
	}
	if profile := call(t, session, "rpc_get_profile", ""); profile["best_streak"] != float64(max(best, p3)) || profile["xp"] != float64(best+p3) {
		t.Errorf("profil : %v, attendu best_streak %d", profile, max(best, p3))
	}
	// Champ absent : rien ne change, la nouvelle série continue.
	if fourth := ask(t, session, smallRoom); fourth.out["wave"] != float64(2) {
		t.Errorf("demande sans le champ : %v, attendu la vague 2", fourth.out)
	}
	for _, value := range []string{`"true"`, `1`, `null`} {
		if code := errorCode(call(t, session, "rpc_request_encounter", `{"playable_area_m2":12,"device_tier":"A","streak_ended":`+value+`}`)); code != "INVALID_ARGUMENT" {
			t.Errorf("streak_ended = %s : code %q", value, code)
		}
	}
}
