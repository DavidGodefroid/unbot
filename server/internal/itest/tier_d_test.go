//go:build integration

package itest

import (
	"encoding/json"
	"strings"
	"testing"
)

// requestTier demande une rencontre sans cellule au niveau d'appareil tier et la vieillit
// de dix minutes, comme request.
func requestTier(t *testing.T, session *Session, tier string) issued {
	t.Helper()
	out := call(t, session, "rpc_request_encounter", `{"playable_area_m2":12,"device_tier":"`+tier+`"}`)
	e := issued{out: out}
	e.id, _ = out["encounter_id"].(string)
	raw, _ := json.Marshal(out["robots"])
	if err := json.Unmarshal(raw, &e.robots); err != nil || e.id == "" || len(e.robots) < 2 {
		t.Fatalf("rpc_request_encounter %s : %v (%v)", tier, out, err)
	}
	sqlExec(t, `UPDATE encounters SET issued_at = issued_at - interval '10 minutes' WHERE id = '`+e.id+`'`)
	return e
}

// ownScore rend le score du joueur dans un classement, nil s'il n'y est pas.
func ownScore(t *testing.T, session *Session, kind string) any {
	t.Helper()
	own, _ := call(t, session, "rpc_get_leaderboard", `{"kind":"`+kind+`"}`)["own"].(map[string]any)
	return own["score"]
}

// ADR 0016 de bout en bout, à travers Nakama : une rencontre D crédite l'expérience mais
// n'entre dans aucun classement, la série qui la contient non plus ; la rencontre garde
// son niveau, que l'export rend.
func TestTierDEndToEnd(t *testing.T) {
	session := login(t, "niveau-d")
	d := requestTier(t, session, "D")
	s, points := honest(d, 0)
	if out := complete(t, session, s); out["points"] != float64(points) || out["xp_total"] != float64(points) {
		t.Fatalf("complétion D : %v, attendu %d points", out, points)
	}
	if row := sqlExec(t, `SELECT device_tier FROM encounters WHERE id = '`+d.id+`'`); row != "D" {
		t.Errorf("niveau gardé : %q", row)
	}
	profile := call(t, session, "rpc_get_profile", "")
	weekly, best := ownScore(t, session, "WEEKLY"), ownScore(t, session, "BEST_STREAK")
	if profile["xp"] != float64(points) || profile["best_streak"] != 0.0 || weekly != nil || best != nil {
		t.Errorf("après D : profil %v, semaine %v, meilleure série %v (attendu hors classement)", profile, weekly, best)
	}
	// Rencontre A dans la même série : ses points comptent pour la semaine, la série reste
	// hors du classement de la meilleure série.
	a := requestTier(t, session, "A")
	s, pointsA := honest(a, len(d.robots))
	complete(t, session, s)
	if weekly, best = ownScore(t, session, "WEEKLY"), ownScore(t, session, "BEST_STREAK"); weekly != float64(pointsA) || best != nil {
		t.Errorf("A après D : semaine %v (attendu %d), meilleure série %v (attendu absente)", weekly, pointsA, best)
	}
	_, body, err := nakama.RPC(session, "rpc_export_data", "{}")
	if err != nil || !strings.Contains(body, `"device_tier":"D"`) || !strings.Contains(body, `"device_tier":"A"`) || !strings.Contains(body, `"unranked":true`) {
		t.Errorf("export : %s, %v", body, err)
	}
}
