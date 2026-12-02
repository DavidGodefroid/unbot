//go:build integration

package itest

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"
)

// crowdSize est le nombre de comptes des tests qui reproduisent les attaques des
// relectures : chaque défaut y touchait entre 14 et 123 comptes sur 240 à 300.
const crowdSize = 300

// member est un compte d'une foule : sa session, sa rencontre en cours et le résumé
// honnête qu'il en fera. Les autres champs servent à un test ou à un autre.
type member struct {
	device  string
	session *Session
	e       issued
	payload string // résumé honnête de e, en JSON
	points  int
	kills   int
	// Notes prises pendant le test.
	total   int // points attendus au total
	replies []string
	note    string
}

// each lance work pour chaque membre, parallel à la fois.
func each(members []*member, parallel int, work func(i int, m *member)) {
	var wg sync.WaitGroup
	slots := make(chan struct{}, parallel)
	for i, m := range members {
		slots <- struct{}{}
		wg.Go(func() {
			defer func() { <-slots }()
			work(i, m)
		})
	}
	wg.Wait()
}

// crowd crée n comptes neufs.
func crowd(t *testing.T, label string, n int) []*member {
	t.Helper()
	members := make([]*member, n)
	for i := range members {
		members[i] = &member{device: fmt.Sprintf("unbot-itest-%s-%d-%d", label, i, time.Now().UnixNano())}
	}
	each(members, 16, func(_ int, m *member) {
		session, err := nakama.Authenticate(m.device)
		if err != nil {
			t.Error(err)
			return
		}
		m.session = session
	})
	if t.Failed() {
		t.FailNow()
	}
	return members
}

// rpcBody appelle un RPC sans arrêter le test : utilisable depuis une goroutine. Rend le
// corps du module, ou une description de l'échec qui ne ressemble à aucune réponse.
func rpcBody(session *Session, id, payload string) string {
	status, body, err := nakama.RPC(session, id, payload)
	if err != nil || status != http.StatusOK {
		return fmt.Sprintf("ÉCHEC statut %d, %v, %s", status, err, body)
	}
	return body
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

// parseIssued lit la réponse de rpc_request_encounter ; ok est faux si ce n'en est pas une.
func parseIssued(body string) (e issued, ok bool) {
	if json.Unmarshal([]byte(body), &e.out) != nil {
		return e, false
	}
	e.id, _ = e.out["encounter_id"].(string)
	raw, _ := json.Marshal(e.out["robots"])
	return e, json.Unmarshal(raw, &e.robots) == nil && e.id != "" && len(e.robots) > 0
}

// ask demande une rencontre pour le membre (sans cellule si cell est vide) et prépare
// son résumé honnête, celui d'un début de série. Utilisable depuis une goroutine ;
// l'erreur décrit la réponse reçue.
func (m *member) ask(cell string) error {
	payload := `{"playable_area_m2":12,"device_tier":"A"}`
	if cell != "" {
		payload = `{"cell":"` + cell + `","playable_area_m2":12,"device_tier":"A"}`
	}
	body := rpcBody(m.session, "rpc_request_encounter", payload)
	e, ok := parseIssued(body)
	if !ok {
		return fmt.Errorf("rpc_request_encounter : %s", body)
	}
	m.take(e, 0)
	return nil
}

// take prend e pour rencontre en cours du membre et prépare son résumé honnête.
func (m *member) take(e issued, streakKills int) {
	m.e = e
	s, points := honest(e, streakKills)
	data, _ := json.Marshal(s)
	m.payload, m.points, m.kills = string(data), points, len(e.robots)
}

// askAll fait demander une rencontre à chaque membre, puis les vieillit de dix minutes en
// base : le temps écoulé depuis l'émission ne gêne pas les autres contrôles.
func askAll(t *testing.T, members []*member, cell string) {
	t.Helper()
	each(members, 16, func(i int, m *member) {
		if err := m.ask(cell); err != nil {
			t.Errorf("compte n° %d : %v", i, err)
		}
	})
	if t.Failed() {
		t.FailNow()
	}
	age(t, members)
}

// age vieillit de dix minutes la rencontre en cours de chaque membre.
func age(t *testing.T, members []*member) {
	t.Helper()
	sqlExec(t, `UPDATE encounters SET issued_at = issued_at - interval '10 minutes' WHERE id IN (`+
		list(members, func(m *member) string { return "'" + m.e.id + "'" })+`) AND issued_at > now() - interval '5 minutes'`)
}

// list écrit une valeur SQL par membre, séparées par des virgules.
func list(members []*member, value func(m *member) string) string {
	values := make([]string, len(members))
	for i, m := range members {
		values[i] = value(m)
	}
	return strings.Join(values, ",")
}

func users(members []*member) string {
	return list(members, func(m *member) string { return "'" + m.session.UserID + "'" })
}

// drained attend que la file des projections de ces comptes soit vide : le travail d'une
// requête coupée continue côté serveur, et le rattrapage passe toutes les quinze secondes.
func drained(t *testing.T, members []*member) {
	t.Helper()
	empty := func() error {
		left, err := pg.SQL(`SELECT count(*) FROM derived_pending WHERE user_id IN (` + users(members) + `)`)
		if err == nil && left != "0" {
			err = fmt.Errorf("%s projection(s) encore dans la file", left)
		}
		return err
	}
	if err := WaitFor(60*time.Second, empty); err != nil {
		t.Fatal(err)
	}
}

// ledger est la vue « compte par compte » de ce que la base dit d'un joueur : état qui
// fait foi, somme de ses rencontres terminées, classements de la période en cours, copie
// du profil. Une ligne par compte de expected, dont les colonnes x.* sont les attendus.
const ledger = `
	SELECT x.*, p.xp, p.total_kills, p.streak_kills, p.streak_groups, p.best_streak, p.excluded_from_leaderboards AS excluded,
		COALESCE(c.completed, 0) AS completed, COALESCE(c.points, 0) AS completed_points, COALESCE(c.kills, 0) AS completed_kills,
		COALESCE(c.cell_kills, 0) AS cell_kills, COALESCE(o.others, 0) AS not_completed,
		w.score AS weekly, b.score AS best, (s.value->>'xp')::bigint AS copy_xp, s.read AS copy_read, s.write AS copy_write,
		COALESCE(f.flags, 0) AS flags
	FROM expected x
	LEFT JOIN player_state p ON p.user_id = x.user_id
	LEFT JOIN LATERAL (SELECT count(*) AS completed, sum((result->'output'->>'points')::bigint) AS points,
			sum((result->>'kills')::int) AS kills, sum(cell_kills_applied) AS cell_kills
		FROM encounters e WHERE e.user_id = x.user_id AND e.status = 'completed' AND e.result IS NOT NULL) c ON true
	LEFT JOIN LATERAL (SELECT count(*) AS others FROM encounters e
		WHERE e.user_id = x.user_id AND (e.status <> 'completed' OR e.result IS NULL)) o ON true
	LEFT JOIN LATERAL (SELECT count(*) AS flags FROM plausibility_flags f WHERE f.user_id = x.user_id) f ON true
	LEFT JOIN leaderboard_record w ON w.owner_id = x.user_id AND w.leaderboard_id = 'weekly' AND w.expiry_time > now()
	LEFT JOIN leaderboard_record b ON b.owner_id = x.user_id AND b.leaderboard_id = 'best_streak'
	LEFT JOIN storage s ON s.user_id = x.user_id AND s.collection = 'profile' AND s.key = 'profile'`

// faulty compte en base, compte par compte, ceux pour qui la condition wrong est vraie sur
// le grand livre : expected donne les colonnes attendues (après user_id) et leur valeur
// par membre. Une condition indéterminée (NULL : une ligne manque) compte comme un défaut.
// sample montre les cinq premiers comptes en défaut, en entier.
func faulty(t *testing.T, members []*member, columns string, expected func(m *member) string, wrong string) (count int, sample string) {
	t.Helper()
	values := list(members, func(m *member) string { return "('" + m.session.UserID + "'::uuid, " + expected(m) + ")" })
	query := `WITH expected (user_id, ` + columns + `) AS (VALUES ` + values + `), ledger AS (` + ledger + `) `
	if checked := sqlExec(t, query+`SELECT count(*) FROM ledger`); checked != fmt.Sprint(len(members)) {
		t.Fatalf("%s comptes vérifiés en base, attendu %d", checked, len(members))
	}
	count, err := strconv.Atoi(sqlExec(t, query+`SELECT count(*) FROM ledger WHERE (`+wrong+`) IS NOT FALSE`))
	if err != nil {
		t.Fatal(err)
	}
	if count > 0 {
		sample = sqlExec(t, query+`SELECT row_to_json(ledger) FROM ledger WHERE (`+wrong+`) IS NOT FALSE LIMIT 5`)
	}
	return count, sample
}

// audit exige qu'aucun compte ne soit en défaut (voir faulty).
func audit(t *testing.T, members []*member, columns string, expected func(m *member) string, wrong string) {
	t.Helper()
	if count, sample := faulty(t, members, columns, expected, wrong); count != 0 {
		t.Errorf("%d compte(s) sur %d en défaut (%s). Les premiers :\n%s", count, len(members), wrong, sample)
	}
}
