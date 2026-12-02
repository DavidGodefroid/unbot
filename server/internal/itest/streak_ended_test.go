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

// streakRow lit la série du joueur en base : robots, score, groupes, armes prêtées, record, expérience.
func streakRow(t *testing.T, session *Session) string {
	t.Helper()
	return sqlExec(t, `SELECT concat_ws(' ', streak_kills, streak_score, streak_groups, loaned_weapons::text, best_streak, xp)
		FROM player_state WHERE user_id = '`+session.UserID+`'`)
}

// ADR 0006 et ADR 0007, de bout en bout. Une série est en cours (un groupe détruit) et une
// rencontre X est délivrée en vague 2, pas complétée. Le joueur meurt hors connexion ; à
// son retour, le client envoie streak_ended.
//
//   - redélivrance avec le champ : X à l'identique, série remise à zéro dans la demande
//     (record et expérience gardés) ; renvoyer le champ ne change plus rien ;
//   - complétion de X : créditée dans la nouvelle série, depuis le multiplicateur 1. La
//     série vaut alors les robots et les points de X, un groupe ; best_streak est le plus
//     grand de l'ancien record et de ces points, jamais l'ancienne série plus X ;
//   - demande sans le champ : vague 2, la nouvelle série continue ; redemandée sans le
//     champ, la rencontre est redélivrée sans effet sur la série ;
//   - nouvelle rencontre avec le champ : vague 1 (ADR 0006) ;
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
	x := ask(t, session, smallRoom)
	if x.out["wave"] != float64(2) {
		t.Fatalf("rencontre X : %v", x.out)
	}
	// Redélivrance avec streak_ended : X à l'identique, série à zéro.
	for range 2 {
		again := ask(t, session, ended)
		if again.id != x.id || fmt.Sprint(again.out) != fmt.Sprint(x.out) {
			t.Fatalf("redélivrance avec streak_ended : %v, attendu X à l'identique %v", again.out, x.out)
		}
		if state := streakRow(t, session); state != fmt.Sprintf("0 0 0 [] %d %d", p1, p1) {
			t.Fatalf("état après la redélivrance : %q, attendu la série à zéro, record et expérience à %d", state, p1)
		}
	}
	// X est créditée dans la nouvelle série.
	sx, px := honest(x, 0)
	_, pOld := honest(x, kills) // ce que X aurait rapporté dans l'ancienne série
	out := complete(t, session, sx)
	if out["points"] != float64(px) || out["streak_score"] != float64(px) || out["multiplier"] == float64(1) {
		t.Fatalf("complétion de X : %v, attendu %d points depuis le multiplicateur 1", out, px)
	}
	best := max(p1, px)
	if state := streakRow(t, session); state != fmt.Sprintf("%d %d 1 [] %d %d", len(x.robots), px, best, p1+px) {
		t.Errorf("état après X : %q, attendu la série de X seule (%d robots, %d points, un groupe), record %d", state, len(x.robots), px, best)
	}
	if best >= p1+pOld {
		t.Errorf("record %d : le cas ne montre rien (ancienne série + X = %d)", best, p1+pOld)
	}
	if profile := call(t, session, "rpc_get_profile", ""); profile["best_streak"] != float64(best) || profile["xp"] != float64(p1+px) {
		t.Errorf("profil : %v, attendu best_streak %d, jamais %d", profile, best, p1+pOld)
	}
	// Sans le champ : vague 2, puis redélivrance sans effet sur la série.
	next := ask(t, session, smallRoom)
	if next.out["wave"] != float64(2) {
		t.Fatalf("demande sans le champ : %v, attendu la vague 2", next.out)
	}
	kept := streakRow(t, session)
	if again := ask(t, session, smallRoom); again.id != next.id || streakRow(t, session) != kept {
		t.Errorf("redélivrance sans le champ : %s (attendu %s), série %q puis %q", again.id, next.id, kept, streakRow(t, session))
	}
	sn, pn := honest(next, len(x.robots))
	if out := complete(t, session, sn); out["points"] != float64(pn) || out["streak_score"] != float64(px+pn) {
		t.Fatalf("rencontre suivante : %v, attendu %d points et une série à %d", out, pn, px+pn)
	}
	best = max(best, px+pn)
	// Nouvelle rencontre avec le champ : la série se termine avant la composition.
	fresh := ask(t, session, ended)
	if fresh.out["wave"] != float64(1) {
		t.Fatalf("nouvelle rencontre avec streak_ended : %v, attendu la vague 1", fresh.out)
	}
	if state := streakRow(t, session); state != fmt.Sprintf("0 0 0 [] %d %d", best, p1+px+pn) {
		t.Errorf("état après la demande : %q", state)
	}
	for _, value := range []string{`"true"`, `1`, `null`} {
		if code := errorCode(call(t, session, "rpc_request_encounter", `{"playable_area_m2":12,"device_tier":"A","streak_ended":`+value+`}`)); code != "INVALID_ARGUMENT" {
			t.Errorf("streak_ended = %s : code %q", value, code)
		}
	}
}

// ADR 0007, résumé perdu puis mort hors connexion. Le client a terminé X mais son résumé
// s'est perdu : X reste « issued ». Il meurt ensuite hors connexion. Game.Net rejoue les
// résumés en attente AVANT tout autre appel (RpcBackend.RequestEncounterAsync, FlushPending) :
// le résumé de X arrive avant la demande qui porte streak_ended, et X est créditée dans
// l'ancienne série. La demande clôt ensuite cette série, record compris, et rend une
// nouvelle rencontre en vague 1. Rien ne change côté serveur : ce test montre cet ordre.
func TestReplayedSummaryBeforeStreakEndedEndToEnd(t *testing.T) {
	session := crowd(t, "resume-perdu", 1)[0].session
	const ended = `{"playable_area_m2":12,"device_tier":"A","streak_ended":true}`
	first := ask(t, session, smallRoom)
	s1, p1 := honest(first, 0)
	if out := complete(t, session, s1); out["points"] != float64(p1) {
		t.Fatalf("première rencontre : %v", out)
	}
	x := ask(t, session, smallRoom)
	// Le résumé de X, perdu à son premier envoi, est rejoué en tête : ancienne série.
	sx, px := honest(x, len(first.robots))
	if out := complete(t, session, sx); out["points"] != float64(px) || out["streak_score"] != float64(p1+px) {
		t.Fatalf("résumé rejoué : %v, attendu %d points dans une série à %d", out, px, p1+px)
	}
	kills := len(first.robots) + len(x.robots)
	if state := streakRow(t, session); state != fmt.Sprintf("%d %d 2 [] %d %d", kills, p1+px, p1+px, p1+px) {
		t.Fatalf("état après le résumé rejoué : %q", state)
	}
	// Puis la demande avec streak_ended : série close après le crédit, nouvelle rencontre.
	fresh := ask(t, session, ended)
	if fresh.id == x.id || fresh.out["wave"] != float64(1) {
		t.Fatalf("demande avec streak_ended : %v, attendu une nouvelle rencontre en vague 1", fresh.out)
	}
	closed := fmt.Sprintf("0 0 0 [] %d %d", p1+px, p1+px)
	if state := streakRow(t, session); state != closed {
		t.Errorf("état après la demande : %q, attendu %q (série à zéro, record %d)", state, closed, p1+px)
	}
	// Rejouer encore le résumé de X rend la sortie d'origine sans rien créditer.
	if out := complete(t, session, sx); out["points"] != float64(px) || streakRow(t, session) != closed {
		t.Errorf("second rejeu : %v, état %q", out, streakRow(t, session))
	}
}
