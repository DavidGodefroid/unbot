//go:build integration

package itest

import (
	"encoding/json"
	"fmt"
	"net/http"
	"regexp"
	"strconv"
	"strings"
	"testing"
	"time"

	"github.com/uber/h3-go/v4"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
	"github.com/davidgodefroid/unbot/server/internal/threat"
)

// Valeurs de docs/spec.md, section 2 : vie et points par robot. Pistolet : 20 dégâts,
// 3 tirs/s, point faible ×2, soit 40 par balle et 120 par seconde au mieux.
var (
	robotHealth = map[string]int{"SCOUT": 40, "SOLDIER": 100, "BRUTE": 250, "MARKSMAN": 80}
	robotPoints = map[string]int{"SCOUT": 10, "SOLDIER": 25, "BRUTE": 60, "MARKSMAN": 100}
)

// Cellules des tests qui créditent des kills : une par test, pour que leurs kills ne se
// mélangent pas (la menace d'une cellule en dépend, et change à la frontière de période).
const (
	cellRequest = iota
	cellHonest
	cellSettlement
	cellKill
	cellExport
	cellDeletion
	cellDeletionDuringCompletion
	cellExportRows
)

// encounterCell rend une cellule à distance 3 de l'exemple : ni l'exemple ni ses voisines
// (tests de cellule), ni l'anneau 2 (course des suppressions). index est une des
// constantes ci-dessus.
func encounterCell(t *testing.T, index int) string {
	t.Helper()
	ring, err := h3.CellFromString(sampleCell).GridRing(3)
	if err != nil || len(ring) != 18 {
		t.Fatalf("GridRing : %v, %v", ring, err)
	}
	return ring[index].String()
}

// issued est une rencontre délivrée par rpc_request_encounter.
type issued struct {
	id     string
	robots []spawn.Robot
	out    map[string]any
}

// request demande une rencontre de petite surface (2 à 3 robots) et la vieillit de dix
// minutes en base : le temps écoulé depuis l'émission ne gêne pas les autres contrôles.
func request(t *testing.T, session *Session, cell string) issued {
	t.Helper()
	payload := `{"playable_area_m2":12,"device_tier":"A"}`
	if cell != "" {
		payload = `{"cell":"` + cell + `","playable_area_m2":12,"device_tier":"A"}`
	}
	out := call(t, session, "rpc_request_encounter", payload)
	e := issued{out: out}
	e.id, _ = out["encounter_id"].(string)
	raw, _ := json.Marshal(out["robots"])
	if err := json.Unmarshal(raw, &e.robots); err != nil || e.id == "" || len(e.robots) < 2 {
		t.Fatalf("rpc_request_encounter : %v (%v)", out, err)
	}
	sqlExec(t, `UPDATE encounters SET issued_at = issued_at - interval '10 minutes' WHERE id = '`+e.id+`'`)
	return e
}

func sqlExec(t *testing.T, script string) string {
	t.Helper()
	out, err := pg.SQL(script)
	if err != nil {
		t.Fatalf("%s : %v", script, err)
	}
	return out
}

// summary est un résumé de combat ; honest le remplit à la limite de chaque contrôle.
type summary struct {
	EncounterID string `json:"encounter_id"`
	DurationMs  int    `json:"duration_ms"`
	ShotsFired  int    `json:"shots_fired"`
	Kills       []kill `json:"kills"`
	DamageTaken int    `json:"damage_taken"`
	Died        bool   `json:"died"`
}

type kill struct {
	RobotID   int    `json:"robot_id"`
	Weapon    string `json:"weapon"`
	WeakPoint bool   `json:"weak_point"`
	AtMs      int    `json:"at_ms"`
}

// honest détruit tous les robots au pistolet avec le moins de balles possible
// (⌈vie ÷ 40⌉ chacun) dans la durée la plus courte admise (voir limits), le dernier kill
// à la dernière milliseconde. points est le score attendu pour une série qui compte déjà
// streakKills robots.
func honest(e issued, streakKills int) (s summary, points int) {
	s = summary{EncounterID: e.id, DamageTaken: 12}
	for i, robot := range e.robots {
		s.ShotsFired += (robotHealth[robot.Type] + 39) / 40
		s.Kills = append(s.Kills, kill{RobotID: robot.RobotID, Weapon: "PISTOL", WeakPoint: true})
		// Points × (1 + 0,1 × robots déjà détruits), arrondi au plus proche, demie vers le haut.
		points += (robotPoints[robot.Type]*(10+streakKills+i) + 5) / 10
	}
	_, s.DurationMs = limits(e)
	s.Kills[len(s.Kills)-1].AtMs = s.DurationMs
	return s, points
}

// limits rend les deux durées minimales d'un combat au pistolet seul, en millisecondes.
// La première balle part à l'instant zéro, les suivantes tous les tiers de seconde, et le
// serveur tolère 100 ms : damageMs est le temps de tirer ⌈vie totale ÷ 40⌉ balles
// (contrôle min_duration), fireMs celui de tirer ⌈vie ÷ 40⌉ balles par robot (contrôle
// fire_rate), toujours au moins aussi long.
func limits(e issued) (damageMs, fireMs int) {
	health, shots := 0, 0
	for _, robot := range e.robots {
		health += robotHealth[robot.Type]
		shots += (robotHealth[robot.Type] + 39) / 40
	}
	interval := func(bullets int) int { return max(0, ((bullets-1)*1000+2)/3-100) }
	return interval((health + 39) / 40), interval(shots)
}

func complete(t *testing.T, session *Session, s summary) map[string]any {
	t.Helper()
	payload, _ := json.Marshal(s)
	return call(t, session, "rpc_complete_encounter", string(payload))
}

func TestRequestEncounterEndToEnd(t *testing.T) {
	session, cell := login(t, "demande"), encounterCell(t, cellRequest)
	start := awayFromBoundary()
	status, body, err := nakama.RPC(session, "rpc_request_encounter", `{"cell":"`+cell+`","playable_area_m2":34.5,"device_tier":"B"}`)
	if err != nil || status != http.StatusOK {
		t.Fatalf("statut %d, %v, %s", status, err, body)
	}
	var out struct {
		APIVersion  string         `json:"api_version"`
		EncounterID string         `json:"encounter_id"`
		Seed        uint64         `json:"seed"`
		ThreatLevel int            `json:"threat_level"`
		Wave        int            `json:"wave"`
		Robots      []spawn.Robot  `json:"robots"`
		Pickups     []spawn.Pickup `json:"pickups"`
		ExpiresAt   time.Time      `json:"expires_at"`
	}
	if err := json.Unmarshal([]byte(body), &out); err != nil {
		t.Fatalf("corps %s : %v", body, err)
	}
	wantThreat := threat.Base(threatSalt, cell, start, 1, 5)
	if out.APIVersion != "1.0" || out.ThreatLevel != wantThreat || out.Wave != 1 || out.Seed >= 1<<63 ||
		!regexp.MustCompile(`"seed":\d+,`).MatchString(body) || !strings.Contains(body, `"pickups":[]`) {
		t.Errorf("réponse %s : attendu menace %d, vague 1, graine entière sur 63 bits, aucun objet au niveau 1", body, wantThreat)
	}
	// Le groupe est celui que compose la fonction portée de Game.Core avec la graine délivrée.
	cfg, err := balance.Load("../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	want, _ := spawn.Generate(cfg, out.Seed, 34.5, wantThreat, 1, 0, 1, []string{"PISTOL"})
	if fmt.Sprint(out.Robots) != fmt.Sprint(want.Robots) || len(out.Robots) < 4 || len(out.Robots) > 6 {
		t.Errorf("robots %v, attendu %v (4 à 6 pour 34,5 m²)", out.Robots, want.Robots)
	}
	row := sqlExec(t, `SELECT user_id, cell, seed, wave, status, (expires_at - issued_at)::text, composition->>'threat_level',
		jsonb_array_length(composition->'robots'), (now() - issued_at < interval '1 minute')::text, result IS NULL
		FROM encounters WHERE id = '`+out.EncounterID+`'`)
	// Point 9 : le niveau de menace n'est pas gardé dans la composition (colonne vide).
	wantRow := fmt.Sprintf("%s|%s|%d|1|issued|01:00:00||%d|true|t", session.UserID, cell, out.Seed, len(out.Robots))
	if row != wantRow {
		t.Errorf("ligne encounters : %q\nattendu            %q", row, wantRow)
	}
	if delta := time.Until(out.ExpiresAt); delta < 59*time.Minute || delta > time.Hour {
		t.Errorf("expires_at dans %s, attendu une heure", delta)
	}
	// Localisation refusée : menace 2, aucune cellule enregistrée ni créée dans cell_state.
	// La rencontre en cours est redélivrée telle quelle : même corps, quelle que soit l'entrée.
	for _, payload := range []string{`{"cell":"` + cell + `","playable_area_m2":34.5,"device_tier":"B"}`, `{"playable_area_m2":12,"device_tier":"A"}`} {
		if _, again, err := nakama.RPC(session, "rpc_request_encounter", payload); err != nil || again != body {
			t.Errorf("redemande %s : %s (%v)\nattendu la rencontre d'origine : %s", payload, again, err, body)
		}
	}
	before := sqlExec(t, `SELECT count(*) FROM cell_state`)
	nowhere := login(t, "demande-sans-cellule")
	noCell := request(t, nowhere, "")
	if noCell.out["threat_level"] != 2.0 || sqlExec(t, `SELECT cell IS NULL FROM encounters WHERE id = '`+noCell.id+`'`) != "t" ||
		sqlExec(t, `SELECT count(*) FROM cell_state`) != before {
		t.Errorf("sans cellule : %v", noCell.out)
	}
	// Ni la surface ni aucune coordonnée ne sont gardées.
	if stored := sqlExec(t, `SELECT composition::text FROM encounters WHERE id = '`+out.EncounterID+`'`); strings.Contains(stored, "34.5") {
		t.Errorf("composition enregistrée : %s", stored)
	}
	for _, payload := range []string{`{}`, `{"playable_area_m2":0,"device_tier":"A"}`, `{"playable_area_m2":12,"device_tier":"E"}`,
		`{"cell":"48.8566,2.3522","playable_area_m2":12,"device_tier":"A"}`, `{"cell":"881f1d48a3fffff","playable_area_m2":12,"device_tier":"A"}`} {
		if code := errorCode(call(t, session, "rpc_request_encounter", payload)); code != "INVALID_ARGUMENT" {
			t.Errorf("entrée %s : code %q", payload, code)
		}
	}
	if count := sqlExec(t, `SELECT count(*) FROM encounters WHERE user_id IN ('`+session.UserID+`', '`+nowhere.UserID+`')`); count != "2" {
		t.Errorf("%s rencontres enregistrées pour ces deux joueurs, attendu une chacun", count)
	}
}

// 30 rencontres par heure et par compte : la 31e est refusée. Redemander la rencontre en
// cours ne compte pas : chaque rencontre est demandée trois fois, puis terminée.
func TestRequestEncounterRateLimitedEndToEnd(t *testing.T) {
	session, other := login(t, "limite"), login(t, "limite-autre")
	const payload = `{"playable_area_m2":12,"device_tier":"C"}`
	for i := range 30 {
		ids := map[any]bool{}
		for range 3 {
			out := call(t, session, "rpc_request_encounter", payload)
			if errorCode(out) != "" {
				t.Fatalf("demande n° %d : %v", i+1, out)
			}
			ids[out["encounter_id"]] = true
		}
		if len(ids) != 1 {
			t.Fatalf("rencontre n° %d : trois demandes ont rendu %d rencontres", i+1, len(ids))
		}
		sqlExec(t, `UPDATE encounters SET status = 'completed' WHERE user_id = '`+session.UserID+`' AND status = 'issued'`)
	}
	if code := errorCode(call(t, session, "rpc_request_encounter", payload)); code != "RATE_LIMITED" {
		t.Errorf("31e rencontre : code %q, attendu RATE_LIMITED", code)
	}
	if code := errorCode(call(t, other, "rpc_request_encounter", payload)); code != "" {
		t.Errorf("autre compte : code %q", code)
	}
	if count := sqlExec(t, `SELECT count(*) FROM encounters WHERE user_id = '`+session.UserID+`'`); count != "30" {
		t.Errorf("%s lignes pour le compte limité, attendu 30", count)
	}
}

// Résumé honnête à la limite de chaque contrôle : accepté, crédité une seule fois.
func TestCompleteEncounterEndToEnd(t *testing.T) {
	session, cell := login(t, "honnete"), encounterCell(t, cellHonest)
	awayFromBoundary()
	first := request(t, session, cell)
	s, points := honest(first, 0)
	out := complete(t, session, s)
	want := map[string]any{"api_version": "1.0", "points": float64(points), "xp_total": float64(points), "level": 1.0,
		"streak_score": float64(points), "multiplier": float64(10+len(first.robots)) / 10, "unlocked": []any{}}
	if fmt.Sprint(out) != fmt.Sprint(want) {
		t.Fatalf("réponse %v\nattendu %v", out, want)
	}
	row := sqlExec(t, `SELECT status, result->'output'->>'points', result->>'kills', result->>'died' FROM encounters WHERE id = '`+first.id+`'`)
	if row != fmt.Sprintf("completed|%d|%d|false", points, len(first.robots)) {
		t.Errorf("ligne encounters : %q", row)
	}
	if kills := sqlExec(t, `SELECT sum(kills_in_period) FROM cell_state WHERE cell = '`+cell+`'`); kills != strconv.Itoa(len(first.robots)) {
		t.Errorf("kills crédités à la cellule : %s, attendu %d", kills, len(first.robots))
	}
	// Rejeu du même résumé : la sortie d'origine, sans second crédit. Un autre résumé de la
	// même rencontre : refusé.
	if again := complete(t, session, s); fmt.Sprint(again) != fmt.Sprint(want) {
		t.Errorf("rejeu du même résumé : %v\nattendu la sortie d'origine %v", again, want)
	}
	changed := s
	changed.DamageTaken++
	if code := errorCode(complete(t, session, changed)); code != "ALREADY_COMPLETED" {
		t.Errorf("autre résumé de la même rencontre : code %q", code)
	}
	profile := call(t, session, "rpc_get_profile", "")
	if profile["xp"] != float64(points) || profile["total_kills"] != float64(len(first.robots)) || profile["best_streak"] != float64(points) {
		t.Errorf("profil après une rencontre et une double complétion : %v", profile)
	}
	// Le groupe suivant est le deuxième de la série ; le multiplicateur continue.
	second := request(t, session, cell)
	s2, points2 := honest(second, len(first.robots))
	out = complete(t, session, s2)
	if second.out["wave"] != 2.0 || out["points"] != float64(points2) || out["streak_score"] != float64(points+points2) {
		t.Errorf("deuxième groupe : vague %v, réponse %v ; attendu %d points", second.out["wave"], out, points2)
	}
	// Classements : la semaine vaut la somme, la meilleure série le plus haut score atteint.
	total := float64(points + points2)
	for _, kind := range []string{"WEEKLY", "BEST_STREAK"} {
		board := call(t, session, "rpc_get_leaderboard", `{"kind":"`+kind+`","cursor":""}`)
		own, _ := board["own"].(map[string]any)
		if own["user_id"] != session.UserID || own["score"] != total || own["display_name"] != session.Username || own["rank"] == nil ||
			board["kind"] != kind || !strings.Contains(fmt.Sprint(board["entries"]), session.UserID) {
			t.Errorf("%s : %v, attendu %v points pour ce joueur", kind, board, total)
		}
	}
	// Mort : la série retombe à zéro ; la série suivante, plus courte, ne baisse pas le record.
	third := request(t, session, cell)
	s3, points3 := honest(third, len(first.robots)+len(second.robots))
	s3.Died = true
	if out = complete(t, session, s3); third.out["wave"] != 3.0 || out["multiplier"] != 1.0 || out["streak_score"] != total+float64(points3) {
		t.Errorf("mort : vague %v, réponse %v", third.out["wave"], out)
	}
	fourth := request(t, session, cell)
	s4, points4 := honest(fourth, 0)
	complete(t, session, s4)
	weekly := call(t, session, "rpc_get_leaderboard", `{"kind":"WEEKLY"}`)["own"].(map[string]any)["score"]
	best := call(t, session, "rpc_get_leaderboard", `{"kind":"BEST_STREAK"}`)["own"].(map[string]any)["score"]
	if fourth.out["wave"] != 1.0 || weekly != total+float64(points3+points4) || best != total+float64(points3) {
		t.Errorf("après la mort : vague %v, semaine %v, meilleure série %v", fourth.out["wave"], weekly, best)
	}
}
