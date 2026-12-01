//go:build integration

package encounter

import (
	"context"
	"crypto/rand"
	"database/sql"
	"fmt"
	"os"
	"strings"
	"sync"
	"testing"
	"time"

	_ "github.com/jackc/pgx/v5/stdlib" // pilote « pgx », celui de Nakama

	"github.com/davidgodefroid/unbot/server/internal/itest"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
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
	if out, err := pg.ApplyMigrations(); err != nil || !strings.Contains(out, "2 appliquée(s)") {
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
		Composition: Composition{ThreatLevel: 4, Robots: []spawn.Robot{{RobotID: 1, Type: "SOLDIER"}},
			Pickups: []spawn.Pickup{{PickupID: 1, Type: "WEAPON_CRATE", Weapon: "SNIPER_RIFLE"}}},
	}
	if ok, err := store.Issue(ctx, record, issued.Add(-time.Hour), 30); !ok || err != nil {
		t.Fatalf("Issue : %v, %v", ok, err)
	}
	got, found, err := store.Get(ctx, record.ID)
	if err != nil || !found || fmt.Sprintf("%+v", got) != fmt.Sprintf("%+v", record) {
		t.Errorf("relecture %+v (%v, %v)\nattendu   %+v", got, found, err, record)
	}
	if _, found, err := store.Get(ctx, newUser(t, f)); found || err != nil {
		t.Errorf("rencontre inconnue : %v, %v", found, err)
	}
	// Sans cellule : la colonne reste NULL, aucune chaîne vide n'est enregistrée.
	record.ID, record.Cell = newUser(t, f), ""
	if ok, err := store.Issue(ctx, record, issued.Add(-time.Hour), 30); !ok || err != nil {
		t.Fatal(ok, err)
	}
	if got := query(t, `SELECT (cell IS NULL)::text FROM encounters WHERE id = $1::uuid`, record.ID); got != "true" {
		t.Errorf("cell IS NULL = %s pour une rencontre sans cellule", got)
	}
	if _, err := store.Issue(ctx, record, issued, 30); err == nil {
		t.Error("identifiant en double accepté")
	}
}

// 30 demandes par heure : le compte se fait en SQL sur encounters, et 60 demandes
// simultanées du même joueur n'en laissent passer que 30.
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
	if count := query(t, `SELECT count(*)::text FROM encounters WHERE user_id = $1::uuid AND status = 'issued' AND cell IS NULL`, user); limited != 30 || count != "30" {
		t.Errorf("%d demandes refusées, %s lignes ; attendu 30 et 30", limited, count)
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
// seul ferme la rencontre et crédite.
func TestConcurrentCompletionsCreditOnceOnPostgres(t *testing.T) {
	f, store := onPostgres(t)
	for round := range 20 {
		user := newUser(t, f)
		out, _ := f.call(t, f.HandleRequestEncounter, user, `{"cell":"`+sampleCell+`","playable_area_m2":12,"device_tier":"A"}`)
		id, _ := out["encounter_id"].(string)
		record, found, err := store.Get(context.Background(), id)
		if err != nil || !found || len(record.Composition.Robots) == 0 {
			t.Fatalf("rencontre %q : %+v, %v", id, record, err)
		}
		// Résumé honnête : tous les robots au pistolet, point faible à chaque balle.
		kills, shots, health := []string{}, 0, 0
		for _, robot := range record.Composition.Robots {
			hp := f.Balance.Robots.Robots[robot.Type].Health
			health, shots = health+hp, shots+(hp+39)/40
			kills = append(kills, fmt.Sprintf(`{"robot_id":%d,"weapon":"PISTOL","weak_point":true,"at_ms":0}`, robot.RobotID))
		}
		duration := (health*1000 + 119) / 120
		payload := fmt.Sprintf(`{"encounter_id":%q,"duration_ms":%d,"shots_fired":%d,"kills":[%s]}`, id, duration, shots, strings.Join(kills, ","))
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
		stored := f.profiles.profiles[user]
		if credited != 1 || already != len(bodies)-1 || stored.TotalKills != int64(len(kills)) || f.boards.weekly[user] != stored.XP || stored.XP == 0 {
			t.Fatalf("tour %d : %d crédit(s), %d refus, profil %+v, classement %d\n%s", round, credited, already, stored, f.boards.weekly[user], strings.Join(bodies, "\n"))
		}
		if got := query(t, `SELECT status || ' ' || (result->'output'->>'points') FROM encounters WHERE id = $1::uuid`, id); got != fmt.Sprintf("completed %d", stored.XP) {
			t.Fatalf("tour %d : ligne %q, attendu completed %d", round, got, stored.XP)
		}
	}
}

func TestSQLStoreCloseReopenAndFlag(t *testing.T) {
	f, store := onPostgres(t)
	ctx, user := context.Background(), newUser(t, f)
	out, _ := f.call(t, f.HandleRequestEncounter, user, `{"playable_area_m2":12,"device_tier":"A"}`)
	id, _ := out["encounter_id"].(string)
	// Fermeture conditionnelle : seize appels simultanés, un seul gagne.
	wins := make([]bool, 16)
	var wg sync.WaitGroup
	for i := range wins {
		wg.Go(func() {
			closed, err := store.Close(ctx, id, []string{StatusCompleted, StatusRejected}[i%2])
			if err != nil {
				t.Error(err)
			}
			wins[i] = closed
		})
	}
	wg.Wait()
	won := 0
	for _, win := range wins {
		if win {
			won++
		}
	}
	if won != 1 {
		t.Fatalf("%d fermetures réussies sur 16, attendu 1", won)
	}
	// Réouverture : seulement une rencontre « completed » sans résultat.
	if _, err := db.ExecContext(ctx, `UPDATE encounters SET status = 'completed' WHERE id = $1::uuid`, id); err != nil {
		t.Fatal(err)
	}
	if err := store.Reopen(ctx, id); err != nil || query(t, `SELECT status FROM encounters WHERE id = $1::uuid`, id) != StatusIssued {
		t.Errorf("réouverture sans résultat : %v", err)
	}
	if closed, err := store.Close(ctx, id, StatusCompleted); !closed || err != nil {
		t.Fatal(closed, err)
	}
	if err := store.SetResult(ctx, id, []byte(`{"output":{"points":38}}`)); err != nil {
		t.Fatal(err)
	}
	if err := store.Reopen(ctx, id); err != nil || query(t, `SELECT status FROM encounters WHERE id = $1::uuid`, id) != StatusCompleted {
		t.Errorf("une rencontre créditée a été rouverte (%v)", err)
	}
	// Signalements : compte glissant par joueur.
	now := time.Date(2026, 12, 1, 12, 0, 0, 0, time.UTC)
	for i, want := range []int{1, 2, 3} {
		at := now.Add(time.Duration(i) * 12 * time.Hour)
		failures, err := store.Flag(ctx, user, RuleShotsFired, []byte(`{"encounter_id":"`+id+`"}`), at, at.Add(-24*time.Hour))
		if err != nil || failures != min(want, 2) {
			t.Errorf("échec n° %d : %d dans la fenêtre (%v), attendu %d", i+1, failures, err, min(want, 2))
		}
	}
	if failures, err := store.Flag(ctx, newUser(t, f), RuleElapsed, []byte(`{}`), now, now.Add(-24*time.Hour)); err != nil || failures != 1 {
		t.Errorf("autre joueur : %d, %v", failures, err)
	}
	if got := query(t, `SELECT rule || ' ' || (detail->>'encounter_id') FROM plausibility_flags WHERE user_id = $1::uuid LIMIT 1`, user); got != RuleShotsFired+" "+id {
		t.Errorf("ligne de signalement : %q", got)
	}
}

// La cellule est vidée après 24 h et les rencontres échues passent à « expired » : dates
// posées à la main dans la table.
func TestSweepOnPostgres(t *testing.T) {
	f, _ := onPostgres(t)
	ctx, user := context.Background(), newUser(t, f)
	now := time.Date(2027, 3, 1, 12, 0, 0, 0, time.UTC)
	f.now = now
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
			 VALUES ($1::uuid, $2::uuid, $3, 1, 1, '{}', $4, $5, $6)`,
			ids[i], user, sampleCell, issued, issued.Add(time.Hour), row.status); err != nil {
			t.Fatal(err)
		}
	}
	expired, cleared, err := f.Sweep(ctx)
	if err != nil || expired < 2 || cleared < 2 {
		t.Fatalf("Sweep : %d expirée(s), %d cellule(s) effacée(s), %v", expired, cleared, err)
	}
	for i, row := range rows {
		got := query(t, `SELECT status || ' ' || (cell IS NOT NULL)::text FROM encounters WHERE id = $1::uuid`, ids[i])
		if want := fmt.Sprintf("%s %v", row.wantStatus, row.wantCell); got != want {
			t.Errorf("%s : %q, attendu %q", row.label, got, want)
		}
	}
	// Aucune coordonnée nulle part : la table ne porte que la cellule, et plus rien après 24 h.
	if left := query(t, `SELECT count(*)::text FROM encounters WHERE cell IS NOT NULL AND issued_at < $1`, now.Add(-24*time.Hour)); left != "0" {
		t.Errorf("%s cellule(s) de plus de 24 h encore en base", left)
	}
	if expired, cleared, err := f.Sweep(ctx); err != nil || expired != 0 || cleared != 0 {
		t.Errorf("seconde passe : %d, %d, %v ; attendu aucune ligne", expired, cleared, err)
	}
}
