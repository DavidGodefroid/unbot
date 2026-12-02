//go:build integration

package encounter

import (
	"context"
	"crypto/rand"
	"database/sql"
	"fmt"
	"os"
	"reflect"
	"strings"
	"sync"
	"testing"
	"time"

	_ "github.com/jackc/pgx/v5/stdlib" // pilote « pgx », celui de Nakama

	"github.com/davidgodefroid/unbot/server/internal/cell"
	"github.com/davidgodefroid/unbot/server/internal/itest"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// db est ouverte par TestMain sur un PostgreSQL en conteneur, migrations appliquées.
var db *sql.DB

// hostDSN est l'adresse de la base, pour les tests qui ouvrent leur propre connexion.
var hostDSN string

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
	if out, err := pg.ApplyMigrations(); err != nil || !strings.Contains(out, "4 appliquée(s)") {
		fmt.Fprintf(os.Stderr, "migrations : %q, %v\n", out, err)
		return 1
	}
	// Une seconde application ne refait rien : les migrations sont idempotentes.
	if out, err := pg.ApplyMigrations(); err != nil || !strings.Contains(out, "0 appliquée(s), 4 déjà en place") {
		fmt.Fprintf(os.Stderr, "migrations rejouées : %q, %v\n", out, err)
		return 1
	}
	hostDSN = pg.HostDSN
	if db, err = sql.Open("pgx", pg.HostDSN); err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	defer func() { _ = db.Close() }()
	// Sous le max_connections par défaut de PostgreSQL (100), comme le fait Nakama.
	db.SetMaxOpenConns(40)
	return m.Run()
}

// onPostgres rend une fixture dont le stockage est la vraie base : rencontres, état des
// joueurs, file des projections et cell_state. Sauté sans Docker.
func onPostgres(t *testing.T) (*fixture, SQLStore) {
	t.Helper()
	if db == nil {
		t.Skip("UNBOT_INTEGRATION=1 pour lancer ce test contre PostgreSQL")
	}
	f := newFixture(t)
	store := SQLStore{DB: db}
	f.Entropy = rand.Reader // identifiants uniques dans la base partagée, tirages simultanés
	f.Store = store
	f.Cells = &cell.Service{Store: cell.SQLStore{DB: db}, Now: f.Now, Config: cell.ConfigFrom(f.Balance, "sel-de-test")}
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

func exec(t *testing.T, sqlText string, args ...any) {
	t.Helper()
	if _, err := db.ExecContext(context.Background(), sqlText, args...); err != nil {
		t.Fatalf("%s : %v", sqlText, err)
	}
}

// stateRow lit player_state : expérience, série, armes prêtées, records, exclusion.
func stateRow(t *testing.T, userID string) string {
	t.Helper()
	return query(t, `SELECT concat_ws(' ', xp, streak_kills, streak_score, streak_groups, loaned_weapons::text, best_streak, total_kills, excluded_from_leaderboards::text)
		FROM player_state WHERE user_id = $1::uuid`, userID)
}

// fightOnPostgres rend un résumé honnête de la rencontre lue en base.
func (f *fixture) fightOnPostgres(t *testing.T, id string) string {
	t.Helper()
	var record Record
	err := f.Store.Tx(context.Background(), func(tx Tx) (err error) {
		record, _, err = tx.Encounter(id, "")
		return err
	})
	if err != nil || len(record.Composition.Robots) == 0 {
		t.Fatalf("rencontre %q : %+v, %v", id, record, err)
	}
	f.store.mu.Lock()
	f.store.records[id] = &record
	f.store.mu.Unlock()
	return f.fight(id)
}

// Les opérations d'une transaction, une à une, contre la vraie table.
func TestSQLStoreTransaction(t *testing.T) {
	f, store := onPostgres(t)
	ctx, user := context.Background(), newUser(t, f)
	issued := time.Date(2026, 12, 1, 11, 0, 0, 123456000, time.UTC)
	record := Record{
		ID: newUser(t, f), UserID: user, Cell: sampleCell, Seed: 1<<63 - 1, Wave: 3, Status: StatusIssued,
		IssuedAt: issued, ExpiresAt: issued.Add(time.Hour),
		Composition: Composition{Robots: []spawn.Robot{{RobotID: 1, Type: "SOLDIER"}},
			Pickups: []spawn.Pickup{{PickupID: 1, Type: "WEAPON_CRATE", Weapon: "SNIPER_RIFLE"}}},
	}
	tx := func(fn func(tx Tx) error) error { return store.Tx(ctx, fn) }
	// Création du joueur à la demande, insertion, relecture à l'identique.
	err := tx(func(tx Tx) error {
		if _, found, err := tx.Issued(user, true); found || err != nil {
			t.Errorf("rencontre en cours d'un joueur neuf : %v, %v", found, err)
		}
		state, created, err := tx.Player(user)
		if err != nil || !created || !reflect.DeepEqual(*state, profile.State{UserID: user}) {
			t.Errorf("premier état : %+v, créé %v, %v", state, created, err)
		}
		if _, created, _ := tx.Player(user); created {
			t.Error("état créé deux fois")
		}
		return tx.Insert(record)
	})
	if err != nil {
		t.Fatal(err)
	}
	read := func(lock bool) Record {
		var got Record
		if err := tx(func(tx Tx) error {
			byID, found, err := tx.Encounter(record.ID, "")
			open, foundOpen, errOpen := tx.Issued(user, lock)
			if err != nil || errOpen != nil || !found || !foundOpen || !reflect.DeepEqual(byID, open) {
				t.Errorf("lecture par identifiant %+v (%v, %v), par joueur %+v (%v, %v)", byID, found, err, open, foundOpen, errOpen)
			}
			got = byID
			return nil
		}); err != nil {
			t.Fatal(err)
		}
		return got
	}
	if got := read(true); fmt.Sprintf("%+v", got) != fmt.Sprintf("%+v", record) {
		t.Errorf("relecture %+v\nattendu   %+v", got, record)
	}
	// Vie privée : pas de niveau de menace dans ce qui est gardé.
	if got := query(t, `SELECT composition::text FROM encounters WHERE id = $1::uuid`, record.ID); strings.Contains(got, "threat") {
		t.Errorf("composition enregistrée : %s", got)
	}
	// Une seule rencontre « issued » par joueur : la base le garantit, et la transaction
	// qui a tenté d'en insérer une seconde est annulée en entier.
	second := record
	second.ID, second.Cell = newUser(t, f), ""
	err = tx(func(tx Tx) error {
		state, _, _ := tx.Player(user)
		state.XP = 999
		if err := tx.SavePlayer(state); err != nil {
			return err
		}
		return tx.Insert(second)
	})
	if err == nil || !strings.Contains(err.Error(), "encounters_one_issued_per_user") || stateRow(t, user) != "0 0 0 0 [] 0 0 false" {
		t.Fatalf("seconde rencontre en cours : %v, état %q", err, stateRow(t, user))
	}
	// Une erreur de fn annule tout ce qu'elle a écrit.
	err = tx(func(tx Tx) error {
		state, _, _ := tx.Player(user)
		state.XP = 999
		_ = tx.SavePlayer(state)
		_ = tx.Enqueue(user, KindProfile, KindWeekly)
		_, _ = tx.Flag(user, RuleShotsFired, []byte(`{}`), issued, issued.Add(-time.Hour))
		_ = tx.Close(record.ID, StatusRejected, nil, issued, 0)
		return errBoom
	})
	leftovers := query(t, `SELECT (SELECT count(*) FROM derived_pending WHERE user_id = $1::uuid) + (SELECT count(*) FROM plausibility_flags WHERE user_id = $1::uuid)`, user)
	if err != errBoom || stateRow(t, user) != "0 0 0 0 [] 0 0 false" || leftovers != "0" || read(false).Status != StatusIssued { //nolint:errorlint // l'erreur de fn, telle quelle
		t.Fatalf("transaction annulée : %v, état %q, %s ligne(s) restée(s)", err, stateRow(t, user), leftovers)
	}
	// Règlement : état du joueur, fermeture gardée par l'état, signalements glissants, file.
	at := issued.Add(30 * time.Minute)
	err = tx(func(tx Tx) error {
		state, _, _ := tx.Player(user)
		*state = profile.State{UserID: user, XP: 931, Streak: score.Streak{Kills: 3, Score: 51, Groups: 1}, LoanedWeapons: []string{"SNIPER_RIFLE"},
			BestStreak: 51, TotalKills: 59, ExcludedFromLeaderboards: true}
		if err := tx.SavePlayer(state); err != nil {
			return err
		}
		for i, want := range []int{1, 2, 2} { // le premier sort de la fenêtre de 24 h au troisième
			when := issued.Add(time.Duration(i) * 13 * time.Hour)
			if failures, err := tx.Flag(user, RuleShotsFired, []byte(`{"n":1}`), when, when.Add(-24*time.Hour)); err != nil || failures != want {
				t.Errorf("signalement n° %d : %d dans la fenêtre (%v), attendu %d", i+1, failures, err, want)
			}
		}
		if count, err := tx.IssuedSince(user, issued.Add(-time.Second)); err != nil || count != 1 {
			t.Errorf("rencontres délivrées depuis une seconde avant : %d, %v", count, err)
		}
		if count, err := tx.IssuedSince(user, issued); err != nil || count != 0 {
			t.Errorf("rencontres délivrées strictement après l'émission : %d, %v", count, err)
		}
		if err := tx.Enqueue(user, KindProfile, KindWeekly, KindWeekly); err != nil {
			return err
		}
		return tx.Close(record.ID, StatusCompleted, []byte(`{"output":{"points":41}}`), at, 2)
	})
	if err != nil {
		t.Fatal(err)
	}
	if got := stateRow(t, user); got != `931 3 51 1 ["SNIPER_RIFLE"] 51 59 true` {
		t.Errorf("état écrit : %q", got)
	}
	row := query(t, `SELECT concat_ws(' ', status, result->'output'->>'points', (completed_at = $2)::text, cell_kills_applied) FROM encounters WHERE id = $1::uuid`, record.ID, at)
	if row != "completed 41 true 2" {
		t.Errorf("rencontre terminée : %q", row)
	}
	// Garde d'état : une rencontre réglée ne change plus, quelle que soit l'écriture.
	for _, status := range []string{StatusExpired, StatusRejected, StatusCompleted} {
		if err := tx(func(tx Tx) error { return tx.Close(record.ID, status, []byte(`{}`), at, 0) }); err == nil {
			t.Errorf("rencontre terminée passée à %q", status)
		}
	}
	if got := read0(t, store, record.ID); got.Status != StatusCompleted || string(got.Result) != `{"output": {"points": 41}}` {
		t.Errorf("rencontre après les écritures refusées : %+v", got)
	}
	if _, found, _ := issuedOf(t, store, user); found {
		t.Error("une rencontre terminée est encore rendue comme rencontre en cours")
	}
	// Projections : réclamées (repoussées de 15 s, puis 30 s), lues, retirées par Release seul.
	pendingRows := func() string {
		return query(t, `SELECT string_agg(concat_ws(' ', kind, attempts, round(extract(epoch FROM next_attempt_at - now()))), ', ' ORDER BY kind)
			FROM derived_pending WHERE user_id = $1::uuid`, user)
	}
	if got := pendingRows(); got != "profile 0 0, weekly 0 0, weekly 0 0" {
		t.Fatalf("file avant la réclamation : %q", got)
	}
	claim, err := store.Claim(ctx, user)
	if err != nil || len(claim.IDs) != 3 || fmt.Sprint(claim.Kinds) != "[profile weekly]" || pendingRows() != "profile 1 15, weekly 1 15, weekly 1 15" {
		t.Fatalf("réclamation : %+v, %v, file %q", claim, err, pendingRows())
	}
	snapshot, err := store.Snapshot(ctx, user, at)
	if err != nil || !snapshot.AccountExists || snapshot.State == nil || snapshot.State.XP != 931 || snapshot.WeeklyPoints != 41 ||
		!reflect.DeepEqual(snapshot.State.LoanedWeapons, []string{"SNIPER_RIFLE"}) {
		t.Errorf("lecture d'une projection : %+v, %v", snapshot, err)
	}
	if later, _ := store.Snapshot(ctx, user, at.Add(time.Microsecond)); later.WeeklyPoints != 0 {
		t.Errorf("points d'après la complétion : %d", later.WeeklyPoints)
	}
	// Une application qui échoue ne retire rien : les lignes ne sont plus dues, donc plus
	// dans la file des joueurs à servir, et pas réclamées une seconde fois.
	if again, err := store.Claim(ctx, user); err != nil || len(again.IDs) != 0 {
		t.Errorf("seconde réclamation avant l'échéance : %+v, %v", again, err)
	}
	if users, err := store.PendingUsers(ctx, 100000, nil, false); err != nil || strings.Contains(fmt.Sprint(users), user) {
		t.Errorf("joueur repoussé encore dans la file des joueurs dus : %v", err)
	}
	// À l'échéance elles sont dues de nouveau, et le report double.
	exec(t, `UPDATE derived_pending SET next_attempt_at = now() WHERE user_id = $1::uuid`, user)
	if users, err := store.PendingUsers(ctx, 100000, nil, false); err != nil || !strings.Contains(fmt.Sprint(users), user) {
		t.Errorf("file à l'échéance : %v, %v", users, err)
	}
	// Déjà réclamé : plus parmi les jamais tentés, dans aucun des deux ordres.
	if users, err := store.PendingUsers(ctx, 100000, nil, true); err != nil || strings.Contains(fmt.Sprint(users), user) {
		t.Errorf("joueur réclamé parmi les jamais tentés les plus anciens : %v", err)
	}
	if claim, err = store.Claim(ctx, user); err != nil || len(claim.IDs) != 3 || pendingRows() != "profile 2 30, weekly 2 30, weekly 2 30" {
		t.Fatalf("réclamation à l'échéance : %+v, %v, file %q", claim, err, pendingRows())
	}
	// Une projection demandée après la réclamation reste dans la file après le retrait.
	exec(t, `INSERT INTO derived_pending (user_id, kind) VALUES ($1::uuid, 'best_streak')`, user)
	if err := store.Release(ctx, claim); err != nil || pendingRows() != "best_streak 0 0" {
		t.Fatalf("retrait : %v, file %q", err, pendingRows())
	}
	if err := store.Release(ctx, Claim{}); err != nil || pendingRows() != "best_streak 0 0" {
		t.Errorf("retrait d'une réclamation vide : %v, file %q", err, pendingRows())
	}
	// Le report plafonne à 15 min.
	exec(t, `UPDATE derived_pending SET attempts = 40 WHERE user_id = $1::uuid`, user)
	if claim, err = store.Claim(ctx, user); err != nil || pendingRows() != "best_streak 41 900" {
		t.Errorf("report plafonné : %v, file %q", err, pendingRows())
	}
	if err := store.Release(ctx, claim); err != nil || query(t, `SELECT count(*)::text FROM derived_pending WHERE user_id = $1::uuid`, user) != "0" {
		t.Errorf("file vide : %v", err)
	}
	// Un joueur sans état : rien à lire, pas d'erreur ; sans table users, son compte est tenu pour présent.
	ghost := newUser(t, f)
	if snapshot, err := store.Snapshot(ctx, ghost, at); err != nil || snapshot.State != nil || snapshot.WeeklyPoints != 0 || !snapshot.AccountExists {
		t.Errorf("joueur sans état : %+v, %v", snapshot, err)
	}
	// Rencontre inconnue.
	if _, found, err := read0f(store, newUser(t, f)); found || err != nil {
		t.Errorf("rencontre inconnue : %v, %v", found, err)
	}
}

func read0f(store SQLStore, id string) (record Record, found bool, err error) {
	err = store.Tx(context.Background(), func(tx Tx) (err error) {
		record, found, err = tx.Encounter(id, "")
		return err
	})
	return record, found, err
}

func read0(t *testing.T, store SQLStore, id string) Record {
	t.Helper()
	record, found, err := read0f(store, id)
	if err != nil || !found {
		t.Fatalf("rencontre %s : %v, %v", id, found, err)
	}
	return record
}

func issuedOf(t *testing.T, store SQLStore, userID string) (record Record, found bool, err error) {
	t.Helper()
	err = store.Tx(context.Background(), func(tx Tx) (err error) {
		record, found, err = tx.Issued(userID, false)
		return err
	})
	if err != nil {
		t.Fatal(err)
	}
	return record, found, err
}

// Ordre de la file contre PostgreSQL. old et recent n'ont jamais été tentés, failed l'a
// été (notés dans cet ordre) : par défaut recent, old puis failed ; avec oldest, old puis
// recent, sans failed.
func TestPendingUsersOrderOnPostgres(t *testing.T) {
	f, store := onPostgres(t)
	old, failed, recent := newUser(t, f), newUser(t, f), newUser(t, f)
	exec(t, `INSERT INTO derived_pending (user_id, kind, attempts) VALUES ($1::uuid, 'weekly', 0), ($2::uuid, 'weekly', 1), ($3::uuid, 'weekly', 0)`, old, failed, recent)
	t.Cleanup(func() {
		exec(t, `DELETE FROM derived_pending WHERE user_id IN ($1::uuid, $2::uuid, $3::uuid)`, old, failed, recent)
	})
	order := func(oldest bool) string {
		users, err := store.PendingUsers(context.Background(), 100000, nil, oldest)
		if err != nil {
			t.Fatal(err)
		}
		var out []string
		for _, u := range users {
			switch u.UserID {
			case old, failed, recent:
				out = append(out, map[string]string{old: "old", failed: "failed", recent: "recent"}[u.UserID]+fmt.Sprint(u.Failed))
			}
		}
		return strings.Join(out, " ")
	}
	if got := order(false); got != "recentfalse oldfalse failedtrue" {
		t.Errorf("ordre par défaut : %q", got)
	}
	if got := order(true); got != "oldfalse recentfalse" {
		t.Errorf("plus anciens jamais tentés : %q", got)
	}
}

// 60 demandes simultanées d'un même joueur, contre PostgreSQL : une seule rencontre
// « issued », la même pour toutes, sans panne ni interblocage. Puis la limite de 30 par
// heure : elle compte les rencontres créées, pas les redemandes.
func TestConcurrentRequestsAndRateLimitOnPostgres(t *testing.T) {
	f, _ := onPostgres(t)
	user, other := newUser(t, f), newUser(t, f)
	const payload = `{"playable_area_m2":12,"device_tier":"A"}`
	bodies := make([]string, 60)
	var wg sync.WaitGroup
	for i := range bodies {
		wg.Go(func() {
			body, err := rpc.Call(context.Background(), f.HandleRequestEncounter, user, payload)
			bodies[i] = fmt.Sprint(body, err)
		})
	}
	wg.Wait()
	for i, body := range bodies {
		if body != bodies[0] || !strings.Contains(body, `"encounter_id"`) {
			t.Fatalf("demande n° %d : %s\nla première a reçu : %s", i, body, bodies[0])
		}
	}
	if counts := query(t, `SELECT count(*) || ' ' || count(*) FILTER (WHERE status = 'issued') FROM encounters WHERE user_id = $1::uuid`, user); counts != "1 1" {
		t.Fatalf("lignes après 60 demandes simultanées : %q, attendu une seule, en cours", counts)
	}
	// 29 rencontres de plus, chacune terminée avant la suivante : 30 dans l'heure.
	for i := range 29 {
		exec(t, `UPDATE encounters SET status = 'completed' WHERE user_id = $1::uuid AND status = 'issued'`, user)
		if out, err := f.call(t, f.HandleRequestEncounter, user, payload); err != nil || code(out) != "" {
			t.Fatalf("demande n° %d : %v, %v", i+2, out, err)
		}
	}
	// À la limite : la rencontre en cours est encore redélivrée ; une fois terminée, la
	// suivante est refusée.
	current, _, _ := issuedOf(t, SQLStore{DB: db}, user)
	if out, _ := f.call(t, f.HandleRequestEncounter, user, payload); out["encounter_id"] != current.ID {
		t.Errorf("redemande à la limite : %v, attendu la rencontre %s", out, current.ID)
	}
	exec(t, `UPDATE encounters SET status = 'completed' WHERE user_id = $1::uuid AND status = 'issued'`, user)
	if out, _ := f.call(t, f.HandleRequestEncounter, user, payload); code(out) != "RATE_LIMITED" {
		t.Errorf("31e rencontre de l'heure : %v", out)
	}
	if out, _ := f.call(t, f.HandleRequestEncounter, other, payload); code(out) != "" {
		t.Errorf("autre compte : %v", out)
	}
	// La fenêtre glisse : une rencontre vieille de plus d'une heure ne compte plus.
	exec(t, `UPDATE encounters SET issued_at = issued_at - interval '61 minutes' WHERE id = (SELECT id FROM encounters WHERE user_id = $1::uuid LIMIT 1)`, user)
	first, _ := f.call(t, f.HandleRequestEncounter, user, payload)
	exec(t, `UPDATE encounters SET status = 'completed' WHERE user_id = $1::uuid AND status = 'issued'`, user)
	second, _ := f.call(t, f.HandleRequestEncounter, user, payload)
	if code(first) != "" || code(second) != "RATE_LIMITED" {
		t.Errorf("après le glissement de la fenêtre : %v puis %v", first, second)
	}
}

// 100 rpc_complete_encounter simultanés pour la même rencontre, contre PostgreSQL : un
// seul crédit, dans l'état du joueur, la cellule, la file et les classements.
func TestConcurrentCompletionsCreditOnceOnPostgres(t *testing.T) {
	f, _ := onPostgres(t)
	for round := range 5 {
		user := newUser(t, f)
		id, wave := f.request(t, user)
		if wave != "1" {
			t.Fatalf("tour %d : première rencontre d'un joueur en vague %s", round, wave)
		}
		payload := f.fightOnPostgres(t, id)
		other := strings.Replace(payload, `"shots_fired":`, `"damage_taken":7,"shots_fired":`, 1)
		kills := strings.Count(payload, "robot_id")
		before := query(t, `SELECT COALESCE(sum(kills_in_period), 0)::text FROM cell_state WHERE cell = $1`, sampleCell)
		f.now = f.now.Add(time.Minute)
		bodies := make([]string, 100)
		var wg sync.WaitGroup
		for i := range bodies {
			wg.Go(func() {
				body, err := rpc.Call(context.Background(), f.HandleCompleteEncounter, user, []string{payload, other}[i%2])
				bodies[i] = body + fmt.Sprint(err)
			})
		}
		wg.Wait()
		outputs, already := 0, 0
		for _, body := range bodies {
			switch {
			case strings.Contains(body, `"points":`) && strings.HasSuffix(body, "<nil>"):
				outputs++
			case strings.Contains(body, "ALREADY_COMPLETED"):
				already++
			}
		}
		xp := query(t, `SELECT xp::text FROM player_state WHERE user_id = $1::uuid`, user)
		after := query(t, `SELECT (sum(kills_in_period) - $2::int)::text FROM cell_state WHERE cell = $1`, sampleCell, before)
		row := query(t, `SELECT concat_ws(' ', status, result->'output'->>'points', cell_kills_applied) FROM encounters WHERE id = $1::uuid`, id)
		// Le gagnant et les 49 rejeux du même résumé reçoivent la sortie ; les 50 autres, non.
		if outputs != 50 || already != 50 || xp == "0" || row != fmt.Sprintf("completed %s %d", xp, kills) || after != fmt.Sprint(kills) ||
			stateRow(t, user) != fmt.Sprintf("%s %d %s 1 [] %s %d false", xp, kills, xp, xp, kills) || fmt.Sprint(f.boards.weekly[user]) != xp || fmt.Sprint(f.boards.best[user]) != xp {
			t.Fatalf("tour %d : %d sortie(s), %d refus, état %q, rencontre %q, %s kill(s) de cellule, classement %d\n%s",
				round, outputs, already, stateRow(t, user), row, after, f.boards.weekly[user], bodies[0])
		}
		if left := query(t, `SELECT count(*)::text FROM derived_pending WHERE user_id = $1::uuid`, user); left != "0" {
			t.Fatalf("tour %d : %s projection(s) restée(s) dans la file", round, left)
		}
	}
}

// Complétions, demandes, projections et rétention mêlées sur les mêmes joueurs : les
// verrous sont toujours pris dans le même ordre, PostgreSQL ne voit aucun interblocage,
// et chaque rencontre est créditée une fois.
func TestMixedLoadTakesLocksInOneOrder(t *testing.T) {
	f, _ := onPostgres(t)
	const players, rounds = 24, 6
	users := make([]string, players)
	for i := range users {
		users[i] = newUser(t, f)
	}
	var failures sync.Map
	var wg sync.WaitGroup
	stop := make(chan struct{})
	var sweeper sync.WaitGroup
	sweeper.Go(func() { // la rétention et le rattrapage tournent pendant tout le test
		for {
			select {
			case <-stop:
				return
			default:
				if _, _, err := f.Sweep(context.Background()); err != nil {
					failures.Store("rétention", err)
				}
			}
		}
	})
	for _, user := range users {
		wg.Go(func() {
			for round := range rounds {
				out, err := rpc.Call(context.Background(), f.HandleRequestEncounter, user, smallRoom)
				if err != nil || !strings.Contains(out, `"encounter_id":"`) {
					failures.Store(user, fmt.Sprint("demande ", round, " : ", out, err))
					return
				}
				id := out[strings.Index(out, `"encounter_id":"`)+16:][:36]
				// Dix minutes de plus au compteur : le temps écoulé depuis l'émission ne gêne pas.
				if _, err := db.ExecContext(context.Background(), `UPDATE encounters SET issued_at = issued_at - interval '10 minutes' WHERE id = $1::uuid`, id); err != nil {
					failures.Store(user, err)
				}
				payload := f.fightOnPostgresQuiet(id)
				var inner sync.WaitGroup
				for range 3 { // la complétion, son rejeu et une redemande se croisent
					inner.Go(func() {
						if body, err := rpc.Call(context.Background(), f.HandleCompleteEncounter, user, payload); err != nil || !strings.Contains(body, `"points"`) {
							failures.Store(user, fmt.Sprint("complétion ", round, " : ", body, err))
						}
					})
					inner.Go(func() {
						if body, err := rpc.Call(context.Background(), f.HandleRequestEncounter, user, smallRoom); err != nil || strings.Contains(body, `"error"`) {
							failures.Store(user, fmt.Sprint("redemande ", round, " : ", body, err))
						}
					})
				}
				inner.Wait()
				// Le client attend la réponse de complétion avant de redemander : s'il reste
				// une rencontre en cours, c'est la suivante, créée par une redemande.
			}
		})
	}
	wg.Wait()
	close(stop)
	sweeper.Wait()
	failures.Range(func(key, value any) bool {
		t.Errorf("%v : %v", key, value)
		return true
	})
	if _, err := f.Drain(context.Background()); err != nil {
		t.Fatal(err)
	}
	for _, user := range users {
		sums := query(t, `SELECT concat_ws(' ', count(*), COALESCE(sum((result->'output'->>'points')::bigint), 0),
			COALESCE(sum((result->>'kills')::int), 0)) FROM encounters WHERE user_id = $1::uuid AND status = 'completed'`, user)
		state := query(t, `SELECT concat_ws(' ', xp, total_kills) FROM player_state WHERE user_id = $1::uuid`, user)
		if !strings.HasPrefix(sums, fmt.Sprint(rounds, " ")) || strings.TrimPrefix(sums, fmt.Sprint(rounds, " ")) != state ||
			fmt.Sprint(f.boards.weekly[user], " ", f.mirror.objects[user].TotalKills) != state {
			t.Errorf("joueur %s : rencontres terminées %q, état %q, classement %d, copie %+v", user, sums, state, f.boards.weekly[user], f.mirror.objects[user])
		}
	}
}

// fightOnPostgresQuiet fait comme fightOnPostgres sans testing.T, pour les goroutines.
func (f *fixture) fightOnPostgresQuiet(id string) string {
	record, _, _ := read0f(SQLStore{DB: db}, id)
	f.store.mu.Lock()
	f.store.records[id] = &record
	f.store.mu.Unlock()
	return f.fight(id)
}

// Les rencontres échues passent à « expired » et terminent la série de leur joueur ; la
// cellule et la composition sont vidées après 24 h : dates posées à la main dans la table.
// Dernier test du fichier : l'horloge avancée fait expirer les rencontres des autres.
func TestSweepOnPostgres(t *testing.T) {
	f, _ := onPostgres(t)
	ctx := context.Background()
	now := time.Date(2027, 3, 1, 12, 0, 0, 0, time.UTC)
	f.now = now
	rows := []struct {
		label, status string
		age           time.Duration
		wantStatus    string
		wantCell      bool
		wantStreak    bool // la série du joueur est-elle gardée ?
	}{
		{"émise il y a 59 min", StatusIssued, 59 * time.Minute, StatusIssued, true, true},
		{"émise il y a 1 h juste", StatusIssued, time.Hour, StatusIssued, true, true},
		{"émise il y a 1 h et 1 s", StatusIssued, time.Hour + time.Second, StatusExpired, true, false},
		{"terminée il y a 2 h", StatusCompleted, 2 * time.Hour, StatusCompleted, true, true},
		{"rejetée il y a 24 h juste", StatusRejected, 24 * time.Hour, StatusRejected, true, true},
		{"terminée il y a 24 h et 1 s", StatusCompleted, 24*time.Hour + time.Second, StatusCompleted, false, true},
		{"jamais terminée, 3 jours", StatusIssued, 72 * time.Hour, StatusExpired, false, false},
	}
	ids, users := make([]string, len(rows)), make([]string, len(rows))
	for i, row := range rows {
		ids[i], users[i] = newUser(t, f), newUser(t, f)
		issued := now.Add(-row.age)
		exec(t, `INSERT INTO player_state (user_id, xp, streak_kills, streak_score, streak_groups, loaned_weapons, best_streak)
			VALUES ($1::uuid, 700, 9, 300, 2, '["SNIPER_RIFLE"]', 300)`, users[i])
		exec(t, `INSERT INTO encounters (id, user_id, cell, seed, wave, composition, issued_at, expires_at, status)
			 VALUES ($1::uuid, $2::uuid, $3, 1, 1, '{"robots":[{"robot_id":1,"type":"SCOUT"}],"pickups":[]}', $4, $5, $6)`,
			ids[i], users[i], sampleCell, issued, issued.Add(time.Hour), row.status)
	}
	// Une rencontre d'escouade échue, sans joueur : elle expire aussi.
	squad := newUser(t, f)
	exec(t, `INSERT INTO encounters (id, match_id, seed, wave, composition, issued_at, expires_at)
		VALUES ($1::uuid, 'match', 1, 1, '{}', $2, $3)`, squad, now.Add(-2*time.Hour), now.Add(-time.Hour))
	expired, cleared, err := f.Sweep(ctx)
	if err != nil || expired < 3 || cleared < 2 {
		t.Fatalf("Sweep : %d expirée(s), %d cellule(s) effacée(s), %v", expired, cleared, err)
	}
	for i, row := range rows {
		got := query(t, `SELECT status || ' ' || (cell IS NOT NULL)::text || ' ' || (composition <> '{}'::jsonb)::text FROM encounters WHERE id = $1::uuid`, ids[i])
		if want := fmt.Sprintf("%s %v %v", row.wantStatus, row.wantCell, row.wantCell); got != want {
			t.Errorf("%s : %q, attendu %q", row.label, got, want)
		}
		// Échéance : la série et les armes prêtées finissent, l'expérience et le record restent.
		wantState, wantCopy := `700 9 300 2 ["SNIPER_RIFLE"] 300 0 false`, false
		if !row.wantStreak {
			wantState, wantCopy = "700 0 0 0 [] 300 0 false", true
		}
		_, copied := f.mirror.objects[users[i]]
		if got := stateRow(t, users[i]); got != wantState || copied != wantCopy {
			t.Errorf("%s : état %q (copie %v), attendu %q (copie %v)", row.label, got, copied, wantState, wantCopy)
		}
	}
	if got := query(t, `SELECT status FROM encounters WHERE id = $1::uuid`, squad); got != StatusExpired {
		t.Errorf("rencontre d'escouade échue : %s", got)
	}
	// Aucune coordonnée nulle part : la table ne porte que la cellule, et plus rien après 24 h.
	if left := query(t, `SELECT count(*)::text FROM encounters WHERE cell IS NOT NULL AND issued_at < $1`, now.Add(-24*time.Hour)); left != "0" {
		t.Errorf("%s cellule(s) de plus de 24 h encore en base", left)
	}
	if left := query(t, `SELECT count(*)::text FROM derived_pending`); left != "0" {
		t.Errorf("%s projection(s) restée(s) dans la file après la passe", left)
	}
	if expired, cleared, err := f.Sweep(ctx); err != nil || expired != 0 || cleared != 0 {
		t.Errorf("seconde passe : %d, %d, %v ; attendu aucune ligne", expired, cleared, err)
	}
}
