//go:build integration

package encounter

import (
	"context"
	"strings"
	"testing"
	"time"
)

// ADR 0016 contre PostgreSQL : le niveau est gardé dans encounters.device_tier ; la somme
// de la semaine ignore les rencontres D ; la série qui en contient une sort du classement
// de la meilleure série, et player_state le garde d'une transaction à l'autre.
func TestTierDOnPostgres(t *testing.T) {
	f, store := onPostgres(t)
	ctx, user := context.Background(), newUser(t, f)
	play := func(tier string, died bool) {
		t.Helper()
		out, err := f.call(t, f.HandleRequestEncounter, user, `{"playable_area_m2":12,"device_tier":"`+tier+`"}`)
		if err != nil || code(out) != "" {
			t.Fatalf("demande %s : %v, %v", tier, out, err)
		}
		payload := f.fightOnPostgres(t, out["encounter_id"].(string))
		if died {
			payload = strings.Replace(payload, `"kills":`, `"died":true,"kills":`, 1)
		}
		f.now = f.now.Add(time.Minute)
		if out, err = f.call(t, f.HandleCompleteEncounter, user, payload); err != nil || code(out) != "" {
			t.Fatalf("complétion %s : %v, %v", tier, out, err)
		}
	}
	gained := func() string {
		return query(t, `SELECT (best_streak > 0 AND best_streak = best_streak_gain AND NOT streak_unranked)::text FROM player_state WHERE user_id = $1::uuid`, user)
	}
	play("A", false)
	if f.boards.best[user] == 0 || gained() != "true" {
		t.Fatalf("série A : meilleure série %d, état %s", f.boards.best[user], stateRow(t, user))
	}
	play("D", false)
	play("B", false)
	if tiers := query(t, `SELECT string_agg(device_tier, '' ORDER BY issued_at) FROM encounters WHERE user_id = $1::uuid`, user); tiers != "ADB" {
		t.Errorf("niveaux gardés : %q, attendu ADB", tiers)
	}
	ranked := query(t, `SELECT sum((result->'output'->>'points')::bigint)::text FROM encounters WHERE user_id = $1::uuid AND device_tier <> 'D'`, user)
	snapshot, err := store.Snapshot(ctx, user, WeekStart(f.now))
	if err != nil || show(snapshot.WeeklyPoints) != ranked || show(f.boards.weekly[user]) != ranked {
		t.Errorf("semaine : instantané %d, classement %d, attendu %s (A et B seuls) ; %v", snapshot.WeeklyPoints, f.boards.weekly[user], ranked, err)
	}
	state := snapshot.State
	if state == nil || !state.StreakUnranked || state.BestStreak != 0 || state.BestStreakGain != 0 || state.Streak.Score == 0 || f.boards.best[user] != 0 {
		t.Errorf("série avec D : état %+v, meilleure série %d", state, f.boards.best[user])
	}
	data, err := store.Export(ctx, user)
	if err != nil || len(data.Encounters) != 3 || data.Encounters[1].DeviceTier != "D" || !data.State.StreakUnranked {
		t.Errorf("export : %+v, %v", data, err)
	}
	// La mort termine la série D ; la suivante, en C, entre au classement.
	play("B", true)
	if f.boards.best[user] != 0 || query(t, `SELECT (best_streak = 0 AND best_streak_gain = 0 AND NOT streak_unranked)::text FROM player_state WHERE user_id = $1::uuid`, user) != "true" {
		t.Errorf("mort dans la série D : meilleure série %d, état %s", f.boards.best[user], stateRow(t, user))
	}
	play("C", false)
	if f.boards.best[user] == 0 || gained() != "true" {
		t.Errorf("série C après la fin de la série D : meilleure série %d, état %s", f.boards.best[user], stateRow(t, user))
	}
}
