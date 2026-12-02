//go:build integration

package itest

import (
	"encoding/json"
	"fmt"
	"net/http"
	"strings"
	"sync"
	"testing"
	"time"
)

// « Un résumé de combat falsifié est rejeté » (critère de sortie M4) : un cas par
// contrôle, chacun à un cheveu d'un résumé honnête à la limite, sur un compte neuf.
func TestForgedSummariesAreRejectedEndToEnd(t *testing.T) {
	cases := []struct {
		label, rule string
		forge       func(s *summary, e issued)
	}{
		{"durée trop courte", "min_duration", func(s *summary, e issued) {
			damageMs, _ := limits(e)
			s.DurationMs = damageMs - 1
			s.Kills[len(s.Kills)-1].AtMs = s.DurationMs
		}},
		// Une milliseconde sous la durée honnête : la cadence, ou la vie retirée quand les
		// deux bornes se confondent (rule vide : calculée d'après le groupe délivré).
		{"durée trop courte pour les tirs", "", func(s *summary, _ issued) {
			s.DurationMs--
			s.Kills[len(s.Kills)-1].AtMs--
		}},
		{"kills en trop", "kill_count", func(s *summary, e issued) {
			s.Kills = append(s.Kills, kill{RobotID: len(e.robots) + 1, Weapon: "PISTOL", AtMs: s.DurationMs})
		}},
		{"robot inexistant", "unknown_robot", func(s *summary, e issued) { s.Kills[0].RobotID = len(e.robots) + 1 }},
		{"robot détruit deux fois", "duplicate_robot", func(s *summary, _ issued) { s.Kills[1].RobotID = s.Kills[0].RobotID }},
		{"arme non débloquée", "weapon_locked", func(s *summary, _ issued) { s.Kills[0].Weapon = "SNIPER_RIFLE" }},
		{"kill après la fin", "kill_time", func(s *summary, _ issued) { s.Kills[len(s.Kills)-1].AtMs++ }},
		{"trop peu de tirs", "shots_fired", func(s *summary, _ issued) { s.ShotsFired-- }},
		// Pistolet seul : pas plus d'un tir par tiers de seconde, plus un chargeur de 12.
		{"plus de tirs que la cadence n'en permet", "shots_excess", func(s *summary, _ issued) { s.ShotsFired = 1 + (s.DurationMs+100)*3/1000 + 12 + 1 }},
		{"durée supérieure au temps écoulé", "duration_exceeds_elapsed", func(s *summary, _ issued) {
			s.DurationMs = 11 * 60 * 1000 // la rencontre a été émise il y a dix minutes
			s.Kills[len(s.Kills)-1].AtMs = s.DurationMs
		}},
	}
	for i, tc := range cases {
		t.Run(tc.label, func(t *testing.T) {
			session := login(t, fmt.Sprint("faux-", i))
			e := request(t, session, "")
			s, _ := honest(e, 0)
			tc.forge(&s, e)
			rule := tc.rule
			if damageMs, fireMs := limits(e); rule == "" {
				rule = map[bool]string{true: "fire_rate", false: "min_duration"}[fireMs > damageMs]
			}
			if out := complete(t, session, s); errorCode(out) != "IMPLAUSIBLE" {
				t.Fatalf("réponse %v, attendu IMPLAUSIBLE", out)
			}
			row := sqlExec(t, `SELECT e.status, f.rule, f.detail->>'encounter_id' = e.id::text, e.result IS NULL
				FROM encounters e JOIN plausibility_flags f ON f.user_id = e.user_id WHERE e.id = '`+e.id+`'`)
			if row != "rejected|"+rule+"|t|t" {
				t.Errorf("rencontre et signalement : %q, attendu rejected|%s|t|t", row, rule)
			}
			// Aucun crédit, et la rencontre rejetée ne se rejoue pas, même honnêtement.
			honestAgain, _ := honest(e, 0)
			if code := errorCode(complete(t, session, honestAgain)); code != "ALREADY_COMPLETED" {
				t.Errorf("seconde complétion après un rejet : code %q", code)
			}
			profile := call(t, session, "rpc_get_profile", "")
			if profile["xp"] != 0.0 || profile["total_kills"] != 0.0 || profile["excluded_from_leaderboards"] != false {
				t.Errorf("profil après un rejet : %v", profile)
			}
		})
	}
}

// Une rencontre ne peut être terminée qu'une fois, par celui à qui elle a été délivrée,
// et dans l'heure.
func TestCompletionByAnotherPlayerOrAfterAnHour(t *testing.T) {
	owner, thief := login(t, "proprietaire"), login(t, "voleur")
	e := request(t, owner, "")
	s, points := honest(e, 0)
	if code := errorCode(complete(t, thief, s)); code != "NOT_FOUND" {
		t.Errorf("complétion par un autre joueur : code %q, attendu NOT_FOUND", code)
	}
	s.EncounterID = "7c9e6679-7425-40de-944b-e07fc1f90ae7"
	if code := errorCode(complete(t, owner, s)); code != "NOT_FOUND" {
		t.Errorf("rencontre inconnue : code %q", code)
	}
	s.EncounterID = "pas-un-uuid"
	if code := errorCode(complete(t, owner, s)); code != "INVALID_ARGUMENT" {
		t.Errorf("identifiant mal formé : code %q", code)
	}
	// Le destinataire la termine ensuite normalement : la tentative de l'autre n'a rien changé.
	s.EncounterID = e.id
	if out := complete(t, owner, s); out["points"] != float64(points) {
		t.Errorf("complétion par le destinataire : %v", out)
	}
	if xp := call(t, thief, "rpc_get_profile", "")["xp"]; xp != 0.0 {
		t.Errorf("l'autre joueur a reçu %v points d'expérience", xp)
	}
	// Dans l'heure : à 59 minutes oui, à 61 minutes non, tâche de rétention passée ou pas.
	age := func(id, minutes string) {
		sqlExec(t, `UPDATE encounters SET issued_at = now() - interval '`+minutes+` minutes',
			expires_at = now() - interval '`+minutes+` minutes' + interval '1 hour' WHERE id = '`+id+`'`)
	}
	// Une rencontre à la fois : chacune est demandée après la fin de la précédente.
	onTime := request(t, owner, "")
	age(onTime.id, "59")
	onTimeSummary, _ := honest(onTime, len(e.robots))
	if out := complete(t, owner, onTimeSummary); errorCode(out) != "" {
		t.Errorf("complétion à 59 minutes : %v", out)
	}
	late := request(t, owner, "")
	age(late.id, "61")
	lateSummary, _ := honest(late, 0)
	if code := errorCode(complete(t, owner, lateSummary)); code != "EXPIRED" {
		t.Errorf("complétion après une heure : code %q, attendu EXPIRED", code)
	}
	// La tâche de rétention est passée, ou une nouvelle rencontre a été demandée : pareil.
	swept := request(t, owner, "")
	if status := sqlExec(t, `SELECT status FROM encounters WHERE id = '`+late.id+`'`); status != "expired" {
		t.Errorf("rencontre échue après la demande suivante : %s", status)
	}
	if code := errorCode(complete(t, owner, lateSummary)); code != "EXPIRED" {
		t.Errorf("complétion d'une rencontre abandonnée : code %q, attendu EXPIRED", code)
	}
	age(swept.id, "61")
	sqlExec(t, `UPDATE encounters SET status = 'expired' WHERE id = '`+swept.id+`'`)
	sweptSummary, _ := honest(swept, 0)
	if code := errorCode(complete(t, owner, sweptSummary)); code != "EXPIRED" {
		t.Errorf("complétion d'une rencontre expirée par la tâche : code %q, attendu EXPIRED", code)
	}
	if flags := sqlExec(t, `SELECT count(*) FROM plausibility_flags WHERE user_id IN ('`+owner.UserID+`', '`+thief.UserID+`')`); flags != "0" {
		t.Errorf("%s signalement(s) pour des refus qui ne sont pas des contrôles de vraisemblance", flags)
	}
}

// 3 échecs en 24 h excluent des classements, sans bannir ; un 4e joueur honnête y figure.
func TestThreeFailuresExcludeFromLeaderboardsEndToEnd(t *testing.T) {
	cheater, fair := login(t, "tricheur"), login(t, "loyal")
	play := func(session *Session, streakKills int, forge bool) (map[string]any, int) {
		e := request(t, session, "")
		s, _ := honest(e, streakKills)
		if forge {
			s.ShotsFired = 0
		}
		return complete(t, session, s), len(e.robots)
	}
	entries := func(kind string) string {
		return fmt.Sprint(call(t, fair, "rpc_get_leaderboard", `{"kind":"`+kind+`"}`)["entries"])
	}
	// Une rencontre honnête d'abord : le futur exclu est classé.
	out, kills := play(cheater, 0, false)
	if errorCode(out) != "" || !strings.Contains(entries("WEEKLY"), cheater.UserID) {
		t.Fatalf("rencontre honnête du futur exclu : %v", out)
	}
	// Deux échecs vieux de plus de 24 h ne comptent pas avec le suivant.
	for range 2 {
		play(cheater, kills, true)
	}
	sqlExec(t, `UPDATE plausibility_flags SET created_at = now() - interval '25 hours' WHERE user_id = '`+cheater.UserID+`'`)
	play(cheater, kills, true)
	if call(t, cheater, "rpc_get_profile", "")["excluded_from_leaderboards"] != false {
		t.Fatal("exclu alors que les trois échecs ne tiennent pas en 24 h")
	}
	// Deux de plus dans la journée : trois en 24 h.
	play(cheater, kills, true)
	if call(t, cheater, "rpc_get_profile", "")["excluded_from_leaderboards"] != false {
		t.Fatal("exclu au deuxième échec de la fenêtre")
	}
	if out, _ := play(cheater, kills, true); errorCode(out) != "IMPLAUSIBLE" {
		t.Fatalf("troisième échec : %v", out)
	}
	profile := call(t, cheater, "rpc_get_profile", "")
	if profile["excluded_from_leaderboards"] != true || !strings.Contains(nakama.Logs(), "compte "+cheater.UserID+" exclu des classements") {
		t.Fatalf("après trois échecs en 24 h : profil %v, ou avertissement absent du journal", profile)
	}
	// Pas de bannissement : l'exclu joue et progresse, sans figurer aux classements.
	xpBefore := profile["xp"].(float64)
	if out, _ := play(cheater, kills, false); errorCode(out) != "" || out["xp_total"].(float64) <= xpBefore {
		t.Errorf("rencontre honnête d'un exclu : %v", out)
	}
	if out, _ := play(fair, 0, false); errorCode(out) != "" {
		t.Fatalf("joueur honnête : %v", out)
	}
	for _, kind := range []string{"WEEKLY", "BEST_STREAK"} {
		if listed := entries(kind); strings.Contains(listed, cheater.UserID) || !strings.Contains(listed, fair.UserID) {
			t.Errorf("%s : %s ; attendu le joueur honnête %s sans l'exclu %s", kind, listed, fair.UserID, cheater.UserID)
		}
		if board := call(t, cheater, "rpc_get_leaderboard", `{"kind":"`+kind+`"}`); board["own"] != nil {
			t.Errorf("%s : l'exclu a une ligne %v", kind, board["own"])
		}
	}
}

// Dix rpc_complete_encounter simultanés pour la même rencontre, de dix résumés honnêtes
// différents : un seul est crédité, les neuf autres reçoivent ALREADY_COMPLETED. (Les
// rejeux simultanés du même résumé sont dans TestSimultaneousCallsCreditOnceEndToEnd.)
func TestConcurrentCompletionEndToEnd(t *testing.T) {
	session := login(t, "simultane")
	e := request(t, session, "")
	s, points := honest(e, 0)
	bodies := make([]string, 10)
	var wg sync.WaitGroup
	for i := range bodies {
		different := s
		different.DamageTaken = i
		payload, _ := json.Marshal(different)
		wg.Go(func() {
			status, body, err := nakama.RPC(session, "rpc_complete_encounter", string(payload))
			bodies[i] = fmt.Sprintf("%d %v %s", status, err, body)
		})
	}
	wg.Wait()
	credited, already := 0, 0
	for _, body := range bodies {
		switch {
		case strings.HasPrefix(body, "200 <nil> ") && strings.Contains(body, `"points":`):
			credited++
		case strings.Contains(body, "ALREADY_COMPLETED"):
			already++
		}
	}
	profile := call(t, session, "rpc_get_profile", "")
	weekly, _ := call(t, session, "rpc_get_leaderboard", `{"kind":"WEEKLY"}`)["own"].(map[string]any)
	if credited != 1 || already != len(bodies)-1 || profile["xp"] != float64(points) || profile["total_kills"] != float64(len(e.robots)) || weekly["score"] != float64(points) {
		t.Errorf("%d crédit(s), %d refus, profil %v, semaine %v ; attendu un seul crédit de %d points\n%s",
			credited, already, profile, weekly, points, strings.Join(bodies, "\n"))
	}
}

// Classements créés au chargement du module, réservés au serveur ; pagination par 50.
func TestLeaderboardsEndToEnd(t *testing.T) {
	session := login(t, "classements")
	rows := sqlExec(t, `SELECT id, authoritative, COALESCE(reset_schedule, '') FROM leaderboard ORDER BY id`)
	if rows != "best_streak|t|\nweekly|t|0 0 * * 1" {
		t.Errorf("classements en base : %q", rows)
	}
	// La ligne de la semaine expire au prochain lundi 00:00 UTC ; celle de la meilleure série, jamais.
	e := request(t, session, "")
	s, points := honest(e, 0)
	complete(t, session, s)
	now := time.Now().UTC()
	monday := now.Truncate(24*time.Hour).AddDate(0, 0, (8-int(now.Weekday()))%7)
	if !monday.After(now) {
		monday = monday.AddDate(0, 0, 7)
	}
	expiry := sqlExec(t, `SELECT leaderboard_id, extract(epoch FROM expiry_time)::bigint, score FROM leaderboard_record
		WHERE owner_id = '`+session.UserID+`' ORDER BY leaderboard_id`)
	if want := fmt.Sprintf("best_streak|0|%d\nweekly|%d|%d", points, monday.Unix(), points); expiry != want {
		t.Errorf("lignes de classement : %q, attendu %q", expiry, want)
	}
	// Un client ne peut pas écrire son score lui-même.
	status, body, err := nakama.Do(http.MethodPost, "/v2/leaderboard/weekly", session.bearer, map[string]any{"score": "999999"})
	own, _ := call(t, session, "rpc_get_leaderboard", `{"kind":"WEEKLY"}`)["own"].(map[string]any)
	if err != nil || status != http.StatusForbidden || own["score"] != float64(points) {
		t.Errorf("écriture directe par le client : statut %d, %v, %s ; score %v ; attendu 403 et un score inchangé", status, err, body, own["score"])
	}
	// Pages de 50 : les joueurs des autres tests et 55 lignes posées ici se lisent sans doublon.
	for i := range 55 {
		filler := login(t, fmt.Sprint("page-", i))
		sqlExec(t, fmt.Sprintf(`INSERT INTO leaderboard_record (leaderboard_id, owner_id, username, score, expiry_time)
			VALUES ('best_streak', '%s', '%s', %d, 'epoch')`, filler.UserID, filler.Username, 100000+i))
	}
	seen, cursor, pages := map[string]bool{}, "", 0
	for {
		board := call(t, session, "rpc_get_leaderboard", fmt.Sprintf(`{"kind":"BEST_STREAK","cursor":%q}`, cursor))
		entries, _ := board["entries"].([]any)
		pages++
		for _, entry := range entries {
			line := entry.(map[string]any)
			if seen[line["user_id"].(string)] || line["display_name"] == "" {
				t.Fatalf("page %d : ligne en double ou sans pseudonyme : %v", pages, line)
			}
			seen[line["user_id"].(string)] = true
		}
		cursor, _ = board["next_cursor"].(string)
		if len(entries) > 50 || (cursor != "" && len(entries) != 50) || pages > 20 {
			t.Fatalf("page %d : %d entrées, curseur %q", pages, len(entries), cursor)
		}
		if cursor == "" {
			break
		}
	}
	if pages < 2 || len(seen) < 56 || !seen[session.UserID] {
		t.Errorf("%d page(s), %d joueurs lus", pages, len(seen))
	}
	for _, payload := range []string{`{"kind":"DAILY"}`, `{}`, `{"kind":"WEEKLY","cursor":"pas-un-curseur"}`, fmt.Sprintf(`{"kind":"WEEKLY","cursor":%q}`, "bm9u")} {
		if code := errorCode(call(t, session, "rpc_get_leaderboard", payload)); code != "INVALID_ARGUMENT" {
			t.Errorf("entrée %s : code %q, attendu INVALID_ARGUMENT", payload, code)
		}
	}
}
