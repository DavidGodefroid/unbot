//go:build integration

package encounter

import (
	"context"
	"crypto/rand"
	"database/sql"
	"fmt"
	"os"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	_ "github.com/jackc/pgx/v5/stdlib" // pilote « pgx », celui de Nakama

	"github.com/davidgodefroid/unbot/server/internal/itest"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// db est ouverte par TestMain sur un PostgreSQL en conteneur, migrations appliquées.
var db *sql.DB

func TestMain(m *testing.M) {
	if !itest.Enabled() {
		fmt.Println("SAUTÉ : tests d'intégration des rencontres (UNBOT_INTEGRATION=1 pour les lancer)")
		os.Exit(m.Run()) // les tests unitaires du paquet tournent quand même
	}
	os.Exit(run(m))
}

func run(m *testing.M) int {
	pg, err := itest.StartPostgres("encounter")
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	defer pg.Stop()
	if out, err := pg.ApplyMigrations(); err != nil || !strings.Contains(out, "3 appliquée(s)") {
		fmt.Fprintf(os.Stderr, "migrations : %q, %v\n", out, err)
		return 1
	}
	if db, err = sql.Open("pgx", pg.HostDSN); err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	defer func() { _ = db.Close() }()
	return m.Run()
}

// onPostgres rend une fixture dont le stockage est la vraie table. Sauté sans Docker.
func onPostgres(t *testing.T) (*fixture, SQLStore) {
	t.Helper()
	if db == nil {
		t.Skip("UNBOT_INTEGRATION=1 pour lancer ce test contre PostgreSQL")
	}
	f := newFixture(t)
	store := SQLStore{DB: db}
	f.Entropy = rand.Reader // identifiants uniques dans la base partagée, tirages simultanés
	f.Store = store
	return f, store
}

// newUser rend un identifiant de joueur neuf : les tests partagent la base.
func newUser(t *testing.T, f *fixture) string {
	t.Helper()
	id, err := newID(f.Entropy)
	if err != nil {
		t.Fatal(err)
	}
	return id
}

func query(t *testing.T, sqlText string, args ...any) string {
	t.Helper()
	var out sql.NullString
	if err := db.QueryRowContext(context.Background(), sqlText, args...).Scan(&out); err != nil {
		t.Fatalf("%s : %v", sqlText, err)
	}
	return out.String
}

func TestSQLStoreIssueAndGet(t *testing.T) {
	f, store := onPostgres(t)
	ctx, user := context.Background(), newUser(t, f)
	issued := time.Date(2026, 12, 1, 11, 0, 0, 123456000, time.UTC)
	record := Record{
		ID: newUser(t, f), UserID: user, Cell: sampleCell, Seed: 1<<63 - 1, Wave: 3, Status: StatusIssued,
		IssuedAt: issued, ExpiresAt: issued.Add(time.Hour),
		Composition: Composition{Robots: []spawn.Robot{{RobotID: 1, Type: "SOLDIER"}},
			Pickups: []spawn.Pickup{{PickupID: 1, Type: "WEAPON_CRATE", Weapon: "SNIPER_RIFLE"}}},
	}
	var sawAbandoned []bool
	build := func(abandoned bool) (Record, error) {
		sawAbandoned = append(sawAbandoned, abandoned)
		return record, nil
	}
	if ok, abandoned, err := store.Issue(ctx, user, issued.Add(-time.Hour), 30, nil, build); !ok || err != nil || len(abandoned) != 0 {
		t.Fatalf("Issue : %v, %v, %v", ok, abandoned, err)
	}
	got, found, err := store.Get(ctx, record.ID)
	if err != nil || !found || fmt.Sprintf("%+v", got) != fmt.Sprintf("%+v", record) {
		t.Errorf("relecture %+v (%v, %v)\nattendu   %+v", got, found, err, record)
	}
	if _, found, err := store.Get(ctx, newUser(t, f)); found || err != nil {
		t.Errorf("rencontre inconnue : %v, %v", found, err)
	}
	// Point 9 : pas de niveau de menace dans ce qui est gardé.
	if got := query(t, `SELECT composition::text FROM encounters WHERE id = $1::uuid`, record.ID); strings.Contains(got, "threat") {
		t.Errorf("composition enregistrée : %s", got)
	}
	// B4 : la demande suivante ferme la rencontre en cours dans la même transaction, et
	// build l'apprend. Sans cellule : la colonne reste NULL, aucune chaîne vide.
	first := record.ID
	record.ID, record.Cell = newUser(t, f), ""
	if ok, abandoned, err := store.Issue(ctx, user, issued.Add(-time.Hour), 30, nil, build); !ok || err != nil || fmt.Sprint(abandoned) != "["+first+"]" {
		t.Fatalf("deuxième demande : %v, %v, %v", ok, abandoned, err)
	}
	if got := query(t, `SELECT (cell IS NULL)::text FROM encounters WHERE id = $1::uuid`, record.ID); got != "true" || fmt.Sprint(sawAbandoned) != "[false true]" {
		t.Errorf("cell IS NULL = %s pour une rencontre sans cellule ; build a vu %v", got, sawAbandoned)
	}
	// Une rencontre déjà créditée dans le profil est fermée « completed », pas abandonnée.
	second := record.ID
	record.ID = newUser(t, f)
	credited := map[string][]byte{second: []byte(`{"output":{"points":38}}`)}
	if ok, abandoned, err := store.Issue(ctx, user, issued.Add(-time.Hour), 30, credited, build); !ok || err != nil || len(abandoned) != 0 {
		t.Fatalf("troisième demande : %v, %v, %v", ok, abandoned, err)
	}
	states := query(t, `SELECT string_agg(status || COALESCE(' ' || (result->'output'->>'points'), ''), ', ' ORDER BY issued_at, status)
		FROM encounters WHERE user_id = $1::uuid`, user)
	if states != "completed 38, expired, issued" {
		t.Errorf("états du joueur : %q", states)
	}
	// Identifiant en double, ou composition refusée : rien n'est écrit ni fermé.
	if _, _, err := store.Issue(ctx, user, issued, 30, nil, build); err == nil {
		t.Error("identifiant en double accepté")
	}
	if _, _, err := store.Issue(ctx, user, issued, 30, nil, func(bool) (Record, error) { return Record{}, errBoom }); err == nil {
		t.Error("erreur de composition avalée")
	}
	if left := query(t, `SELECT count(*)::text FROM encounters WHERE user_id = $1::uuid AND status = 'issued'`, user); left != "1" {
		t.Errorf("%s rencontre(s) en cours après deux demandes en échec, attendu 1", left)
	}
}

// 30 demandes par heure : le compte se fait en SQL sur encounters, et 60 demandes
// simultanées du même joueur n'en laissent passer que 30, sans panne interne. B4 : une
// seule reste « issued », les autres ont été abandonnées par la suivante.
func TestRateLimitOnPostgres(t *testing.T) {
	f, _ := onPostgres(t)
	user, other := newUser(t, f), newUser(t, f)
	const payload = `{"playable_area_m2":12,"device_tier":"A"}`
	results := make([]string, 60)
	var wg sync.WaitGroup
	for i := range results {
		wg.Go(func() {
			body, err := rpc.Call(context.Background(), f.HandleRequestEncounter, user, payload)
			results[i] = fmt.Sprint(strings.Contains(body, "RATE_LIMITED"), err)
		})
	}
	wg.Wait()
	limited := 0
	for _, result := range results {
		switch result {
		case "true <nil>":
			limited++
		case "false <nil>":
		default:
			t.Fatalf("réponse inattendue : %s", result)
		}
	}
	counts := query(t, `SELECT count(*) || ' ' || count(*) FILTER (WHERE status = 'issued') || ' ' || count(*) FILTER (WHERE status = 'expired')
		FROM encounters WHERE user_id = $1::uuid AND cell IS NULL`, user)
	if limited != 30 || counts != "30 1 29" {
		t.Errorf("%d demandes refusées, lignes %q ; attendu 30 refus et 30 lignes dont 1 en cours et 29 abandonnées", limited, counts)
	}
	if out, _ := f.call(t, f.HandleRequestEncounter, other, payload); code(out) != "" {
		t.Errorf("autre compte : %v", out)
	}
	// La fenêtre glisse : une demande vieille de plus d'une heure ne compte plus.
	if _, err := db.ExecContext(context.Background(),
		`UPDATE encounters SET issued_at = issued_at - interval '61 minutes' WHERE id = (SELECT id FROM encounters WHERE user_id = $1::uuid LIMIT 1)`, user); err != nil {
		t.Fatal(err)
	}
	first, _ := f.call(t, f.HandleRequestEncounter, user, payload)
	second, _ := f.call(t, f.HandleRequestEncounter, user, payload)
	if code(first) != "" || code(second) != "RATE_LIMITED" {
		t.Errorf("après le glissement de la fenêtre : %v puis %v", first, second)
	}
}

// Deux rpc_complete_encounter simultanés pour la même rencontre, contre PostgreSQL : un
// seul crédite et ferme la rencontre.
func TestConcurrentCompletionsCreditOnceOnPostgres(t *testing.T) {
	f, _ := onPostgres(t)
	for round := range 20 {
		user := newUser(t, f)
		id, wave := f.request(t, user)
		if wave != "1" {
			t.Fatalf("tour %d : première rencontre d'un joueur en vague %s", round, wave)
		}
		payload := f.fightOnPostgres(t, id)
		f.now = f.now.Add(time.Minute)
		bodies := make([]string, 12)
		var wg sync.WaitGroup
		for i := range bodies {
			wg.Go(func() {
				body, err := rpc.Call(context.Background(), f.HandleCompleteEncounter, user, payload)
				bodies[i] = body + fmt.Sprint(err)
			})
		}
		wg.Wait()
		credited, already := 0, 0
		for _, body := range bodies {
			switch {
			case strings.Contains(body, `"points":`) && strings.HasSuffix(body, "<nil>"):
				credited++
			case strings.Contains(body, "ALREADY_COMPLETED"):
				already++
			}
		}
		// Le crédit est unique ; plusieurs appels peuvent rendre la sortie d'origine, celui
		// qui a crédité et celui qui a fini de fermer la rencontre.
		stored := f.profiles.profiles[user]
		if credited < 1 || credited+already != len(bodies) || stored.XP == 0 || f.boards.weekly[user] != stored.XP || len(stored.Settled) != 1 {
			t.Fatalf("tour %d : %d sortie(s), %d refus, profil %+v, classement %d\n%s", round, credited, already, stored, f.boards.weekly[user], strings.Join(bodies, "\n"))
		}
		if got := query(t, `SELECT status || ' ' || (result->'output'->>'points') || ' ' || (result ? 'boards_pending')::text FROM encounters WHERE id = $1::uuid`, id); got != fmt.Sprintf("completed %d false", stored.XP) {
			t.Fatalf("tour %d : ligne %q, attendu completed %d false", round, got, stored.XP)
		}
	}
}

// fightOnPostgres rend un résumé honnête de la rencontre lue en base.
func (f *fixture) fightOnPostgres(t *testing.T, id string) string {
	t.Helper()
	record, found, err := f.Store.Get(context.Background(), id)
	if err != nil || !found || len(record.Composition.Robots) == 0 {
		t.Fatalf("rencontre %q : %+v, %v", id, record, err)
	}
	f.store.records[id] = &record
	defer delete(f.store.records, id)
	return f.fight(id)
}

func TestSQLStoreCloseRejectAndDerivedMarks(t *testing.T) {
	f, store := onPostgres(t)
	ctx, user := context.Background(), newUser(t, f)
	now := time.Date(2026, 12, 1, 12, 0, 0, 0, time.UTC)
	status := func(id string) string {
		return query(t, `SELECT status || ' ' || COALESCE(result::text, 'NULL') FROM encounters WHERE id = $1::uuid`, id)
	}
	// Fermeture et rejet conditionnels : seize appels simultanés, un seul gagne ; le rejet
	// et son signalement vont ensemble.
	for round := range 8 {
		id, _ := f.request(t, user)
		wins := make([]string, 16)
		var wg sync.WaitGroup
		for i := range wins {
			wg.Go(func() {
				var won bool
				var err error
				if i%2 == 0 {
					won, err = store.Close(ctx, id, StatusCompleted, []byte(`{"kills":2}`))
				} else {
					won, _, err = store.Reject(ctx, Ref{id, user}, RuleShotsFired, []byte(`{"encounter_id":"`+id+`"}`), now, now.Add(-time.Hour))
				}
				if err != nil {
					t.Error(err)
				}
				wins[i] = map[bool]string{true: []string{StatusCompleted, StatusRejected}[i%2]}[won]
			})
		}
		wg.Wait()
		winner := strings.Join(wins, "")
		flags := query(t, `SELECT count(*)::text FROM plausibility_flags WHERE detail->>'encounter_id' = $1`, id)
		switch {
		case winner == StatusCompleted && status(id) == `completed {"kills": 2}` && flags == "0":
		case winner == StatusRejected && status(id) == "rejected NULL" && flags == "1":
		default:
			t.Fatalf("tour %d : gagnant(s) %q, ligne %q, %s signalement(s)", round, winner, status(id), flags)
		}
	}
	// Une rencontre abandonnée dont le crédit était déjà dans le profil redevient « completed ».
	id, _ := f.request(t, user)
	if closed, err := store.Close(ctx, id, StatusExpired, nil); !closed || err != nil || status(id) != "expired NULL" {
		t.Fatal(closed, err, status(id))
	}
	if closed, err := store.Close(ctx, id, StatusRejected, nil); closed || err != nil {
		t.Errorf("une rencontre expirée a été rejetée (%v)", err)
	}
	result := []byte(`{"output":{"points":38},"boards_pending":true,"cell_pending":true}`)
	if closed, err := store.Close(ctx, id, StatusCompleted, result); !closed || err != nil {
		t.Fatal(closed, err)
	}
	if closed, err := store.Close(ctx, id, StatusCompleted, []byte(`{}`)); closed || err != nil {
		t.Errorf("rencontre terminée fermée une seconde fois (%v)", err)
	}
	// Marques des écritures dérivées : listées, réclamées une seule fois, remises.
	pending, err := store.Pending(ctx, user, 10)
	if err != nil || len(pending) != 1 || pending[0].ID != id || pending[0].UserID != user || !strings.Contains(string(pending[0].Result), "boards_pending") {
		t.Fatalf("en attente : %+v, %v", pending, err)
	}
	if all, err := store.Pending(ctx, "", 1000); err != nil || len(all) < 1 {
		t.Errorf("en attente, tous joueurs : %d, %v", len(all), err)
	}
	claims := make([]bool, 16)
	var wg sync.WaitGroup
	for i := range claims {
		wg.Go(func() { claims[i], _ = store.Claim(ctx, id, taskBoards) })
	}
	wg.Wait()
	if won := strings.Count(fmt.Sprint(claims), "true"); won != 1 {
		t.Errorf("%d réclamations réussies sur 16, attendu 1", won)
	}
	if claimed, err := store.Claim(ctx, id, taskCell); !claimed || err != nil {
		t.Error(claimed, err)
	}
	if pending, err := store.Pending(ctx, user, 10); err != nil || len(pending) != 0 {
		t.Errorf("en attente après réclamation : %+v, %v", pending, err)
	}
	if err := store.Restore(ctx, id, taskCell); err != nil || status(id) != `completed {"output": {"points": 38}, "cell_pending": true}` {
		t.Errorf("marque remise : %v, %s", err, status(id))
	}
	// Signalements : compte glissant par joueur.
	user = newUser(t, f)
	for i, want := range []int{1, 2, 2} {
		id, _ := f.request(t, user)
		at := now.Add(time.Duration(i) * 12 * time.Hour)
		rejected, failures, err := store.Reject(ctx, Ref{id, user}, RuleShotsFired, []byte(`{}`), at, at.Add(-24*time.Hour))
		if err != nil || !rejected || failures != want {
			t.Errorf("échec n° %d : %v, %d dans la fenêtre (%v), attendu %d", i+1, rejected, failures, err, want)
		}
	}
	flagged, err := store.Flagged(ctx, now.Add(-time.Minute), 3)
	if err != nil || !slices.Contains(flagged, user) || slices.Contains(flagged, newUser(t, f)) {
		t.Errorf("comptes à trois échecs : %v, %v", flagged, err)
	}
	if flagged, err := store.Flagged(ctx, now.Add(12*time.Hour), 3); err != nil || slices.Contains(flagged, user) {
		t.Errorf("fenêtre glissante : %v, %v", flagged, err)
	}
}

// Les rencontres échues passent à « expired » et terminent la série ; la cellule et la
// composition sont vidées après 24 h : dates posées à la main dans la table.
func TestSweepOnPostgres(t *testing.T) {
	f, _ := onPostgres(t)
	ctx, user := context.Background(), newUser(t, f)
	now := time.Date(2027, 3, 1, 12, 0, 0, 0, time.UTC)
	f.now = now
	f.profiles.profiles[user] = &profile.Stored{Streak: score.Streak{Kills: 9, Score: 300, Groups: 2}}
	rows := []struct {
		label, status string
		age           time.Duration
		wantStatus    string
		wantCell      bool
	}{
		{"émise il y a 59 min", StatusIssued, 59 * time.Minute, StatusIssued, true},
		{"émise il y a 1 h juste", StatusIssued, time.Hour, StatusIssued, true},
		{"émise il y a 1 h et 1 s", StatusIssued, time.Hour + time.Second, StatusExpired, true},
		{"terminée il y a 2 h", StatusCompleted, 2 * time.Hour, StatusCompleted, true},
		{"rejetée il y a 24 h juste", StatusRejected, 24 * time.Hour, StatusRejected, true},
		{"terminée il y a 24 h et 1 s", StatusCompleted, 24*time.Hour + time.Second, StatusCompleted, false},
		{"jamais terminée, 3 jours", StatusIssued, 72 * time.Hour, StatusExpired, false},
	}
	ids := make([]string, len(rows))
	for i, row := range rows {
		ids[i] = newUser(t, f)
		issued := now.Add(-row.age)
		if _, err := db.ExecContext(ctx,
			`INSERT INTO encounters (id, user_id, cell, seed, wave, composition, issued_at, expires_at, status)
			 VALUES ($1::uuid, $2::uuid, $3, 1, 1, '{"robots":[{"robot_id":1,"type":"SCOUT"}],"pickups":[]}', $4, $5, $6)`,
			ids[i], user, sampleCell, issued, issued.Add(time.Hour), row.status); err != nil {
			t.Fatal(err)
		}
	}
	// Une rencontre d'escouade échue, sans joueur : elle expire aussi.
	squad := newUser(t, f)
	if _, err := db.ExecContext(ctx, `INSERT INTO encounters (id, match_id, seed, wave, composition, issued_at, expires_at)
		VALUES ($1::uuid, 'match', 1, 1, '{}', $2, $3)`, squad, now.Add(-2*time.Hour), now.Add(-time.Hour)); err != nil {
		t.Fatal(err)
	}
	expired, cleared, err := f.Sweep(ctx)
	if err != nil || expired < 2 || cleared < 2 {
		t.Fatalf("Sweep : %d expirée(s), %d cellule(s) effacée(s), %v", expired, cleared, err)
	}
	for i, row := range rows {
		got := query(t, `SELECT status || ' ' || (cell IS NOT NULL)::text || ' ' || (composition <> '{}'::jsonb)::text FROM encounters WHERE id = $1::uuid`, ids[i])
		if want := fmt.Sprintf("%s %v %v", row.wantStatus, row.wantCell, row.wantCell); got != want {
			t.Errorf("%s : %q, attendu %q", row.label, got, want)
		}
	}
	if got := query(t, `SELECT status FROM encounters WHERE id = $1::uuid`, squad); got != StatusExpired {
		t.Errorf("rencontre d'escouade échue : %s", got)
	}
	// B4 : les rencontres échues ont terminé la série du joueur.
	if stored := f.profiles.profiles[user]; stored.Streak != (score.Streak{}) || len(stored.Settled) != 2 {
		t.Errorf("profil après la passe : %+v", stored)
	}
	// Aucune coordonnée nulle part : la table ne porte que la cellule, et plus rien après 24 h.
	if left := query(t, `SELECT count(*)::text FROM encounters WHERE cell IS NOT NULL AND issued_at < $1`, now.Add(-24*time.Hour)); left != "0" {
		t.Errorf("%s cellule(s) de plus de 24 h encore en base", left)
	}
	if expired, cleared, err := f.Sweep(ctx); err != nil || expired != 0 || cleared != 0 {
		t.Errorf("seconde passe : %d, %d, %v ; attendu aucune ligne", expired, cleared, err)
	}
}
