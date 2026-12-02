//go:build integration

package encounter

import (
	"context"
	"database/sql"
	"errors"
	"fmt"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/cell"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// tableRows compte les lignes du joueur dans les quatre tables du jeu qui portent un joueur.
func tableRows(t *testing.T, userID string) string {
	t.Helper()
	return query(t, `SELECT concat_ws(' ', (SELECT count(*) FROM player_state WHERE user_id = $1::uuid),
		(SELECT count(*) FROM encounters WHERE user_id = $1::uuid), (SELECT count(*) FROM plausibility_flags WHERE user_id = $1::uuid),
		(SELECT count(*) FROM derived_pending WHERE user_id = $1::uuid))`, userID)
}

// playOnPostgres fait jouer un joueur neuf contre la vraie base : une rencontre terminée
// (avec sa cellule), une rejetée (un signalement), une en cours. Rend le joueur et la
// rencontre en cours.
func (f *fixture) playOnPostgres(t *testing.T) (user, open string) {
	t.Helper()
	user = newUser(t, f)
	id, _ := f.request(t, user)
	payload := f.fightOnPostgres(t, id)
	f.now = f.now.Add(time.Minute)
	if out, err := f.call(t, f.HandleCompleteEncounter, user, payload); err != nil || code(out) != "" {
		t.Fatalf("complétion : %v, %v", out, err)
	}
	id, _ = f.request(t, user)
	noShot := strings.Replace(f.fightOnPostgres(t, id), `"shots_fired":`, `"shots_fired":0,"x":`, 1)
	if out, err := f.call(t, f.HandleCompleteEncounter, user, noShot); err != nil || code(out) != "IMPLAUSIBLE" {
		t.Fatalf("rejet : %v, %v", out, err)
	}
	f.now = f.now.Add(time.Minute)
	open, _ = f.request(t, user)
	return user, open
}

// Suppression d'un joueur contre PostgreSQL : rien ne reste dans les quatre tables, les
// kills de la cellule restent, l'autre joueur n'est pas touché. Une suppression lancée
// pendant un règlement attend sa fin, puis efface aussi ce qu'il vient d'écrire.
func TestPurgePlayerOnPostgres(t *testing.T) {
	f, store := onPostgres(t)
	ctx := context.Background()
	user, _ := f.playOnPostgres(t)
	other, _ := f.playOnPostgres(t)
	exec(t, `INSERT INTO derived_pending (user_id, kind) VALUES ($1::uuid, 'weekly'), ($2::uuid, 'weekly')`, user, other)
	kills := query(t, `SELECT sum(kills_in_period)::text FROM cell_state WHERE cell = $1`, sampleCell)
	if got := tableRows(t, user); got != "1 3 1 1" {
		t.Fatalf("avant la suppression : %q", got)
	}
	rows, err := store.PurgePlayer(ctx, user)
	if err != nil || rows != 6 || tableRows(t, user) != "0 0 0 0" || tableRows(t, other) != "1 3 1 1" {
		t.Fatalf("suppression : %d ligne(s), %v ; reste %q, autre joueur %q", rows, err, tableRows(t, user), tableRows(t, other))
	}
	if after := query(t, `SELECT sum(kills_in_period)::text FROM cell_state WHERE cell = $1`, sampleCell); after != kills {
		t.Errorf("kills de la cellule : %s, attendu %s (agrégat anonyme, gardé)", after, kills)
	}
	if rows, err := store.PurgePlayer(ctx, user); err != nil || rows != 0 {
		t.Errorf("seconde suppression : %d ligne(s), %v", rows, err)
	}
	// Par le service : les lignes de classement sont retirées aussi.
	if rows, err := f.Purge(ctx, other); err != nil || rows != 6 || tableRows(t, other) != "0 0 0 0" || f.boards.weekly[other] != 0 || f.boards.best[other] != 0 {
		t.Errorf("Purge : %d ligne(s), %v ; reste %q, classements %v", rows, err, tableRows(t, other), f.boards.weekly)
	}

	// Course : un règlement tient la rencontre et le joueur quand la suppression arrive.
	racer, open := f.playOnPostgres(t)
	holding, finish := make(chan struct{}), make(chan struct{})
	settled := make(chan error, 1)
	go func() {
		settled <- store.Tx(ctx, func(tx Tx) error {
			if _, found, err := tx.Encounter(open, racer); err != nil || !found {
				return fmt.Errorf("rencontre en cours : %v, %w", found, err)
			}
			state, _, err := tx.Player(racer)
			if err != nil {
				return err
			}
			close(holding)
			<-finish
			state.XP += 1000
			if err := tx.SavePlayer(state); err != nil {
				return err
			}
			if err := tx.Close(open, StatusCompleted, []byte(`{"output":{"points":1000}}`), time.Now(), 0); err != nil {
				return err
			}
			return tx.Enqueue(racer, KindProfile, KindWeekly, KindBestStreak)
		})
	}()
	<-holding
	purged := make(chan error, 1)
	go func() {
		_, err := store.PurgePlayer(ctx, racer)
		purged <- err
	}()
	select {
	case err := <-purged:
		t.Fatalf("la suppression n'a pas attendu le règlement en cours : %v", err)
	case <-time.After(500 * time.Millisecond):
	}
	close(finish)
	if err := <-settled; err != nil {
		t.Fatalf("règlement pendant la suppression : %v", err)
	}
	if err := <-purged; err != nil || tableRows(t, racer) != "0 0 0 0" {
		t.Errorf("suppression après le règlement : %v, reste %q", err, tableRows(t, racer))
	}
}

// Avec la table des comptes de Nakama : un joueur sans compte est reconnu par la lecture
// d'une projection et par la recherche des orphelins, sur ses lignes de n'importe laquelle
// des quatre tables ; sa projection est abandonnée et ses données effacées.
//
// La table users est posée dans un schéma à part, vu de cette seule connexion : les
// autres tests de ce paquet tournent sans Nakama, donc sans elle.
func TestOrphansAndAbandonedProjectionsOnPostgres(t *testing.T) {
	f, _ := onPostgres(t)
	ctx := context.Background()
	exec(t, `CREATE SCHEMA with_accounts; CREATE TABLE with_accounts.users (id UUID PRIMARY KEY)`)
	t.Cleanup(func() { exec(t, `DROP SCHEMA with_accounts CASCADE`) })
	accountsDB, err := sql.Open("pgx", hostDSN+"&search_path=with_accounts,public")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = accountsDB.Close() })
	store := SQLStore{DB: accountsDB}

	// Sans la table (connexion des autres tests) : personne n'est orphelin.
	if orphans, err := (SQLStore{DB: db}).Orphans(ctx, 10); err != nil || len(orphans) != 0 {
		t.Fatalf("sans table users : %v, %v", orphans, err)
	}
	alive, _ := f.playOnPostgres(t)
	gone, _ := f.playOnPostgres(t)
	flagged, queued, started := newUser(t, f), newUser(t, f), newUser(t, f)
	exec(t, `INSERT INTO with_accounts.users (id) VALUES ($1::uuid)`, alive)
	exec(t, `INSERT INTO plausibility_flags (user_id, rule) VALUES ($1::uuid, 'kill_count')`, flagged)
	exec(t, `INSERT INTO derived_pending (user_id, kind) VALUES ($1::uuid, 'profile')`, queued)
	exec(t, `INSERT INTO encounters (id, user_id, seed, wave, composition, expires_at) VALUES ($1::uuid, $2::uuid, 1, 1, '{}', now())`, newUser(t, f), started)
	// Tous les joueurs des autres tests de la base sont orphelins eux aussi, vus d'ici : on
	// ne regarde que ceux de ce test.
	mine := func(users []string) []string {
		kept := slices.DeleteFunc(slices.Clone(users), func(u string) bool { return !slices.Contains([]string{alive, gone, flagged, queued, started}, u) })
		slices.Sort(kept)
		return kept
	}
	want := mine([]string{gone, flagged, queued, started})
	orphans, err := store.Orphans(ctx, 1_000_000)
	if err != nil || !slices.Equal(mine(orphans), want) {
		t.Fatalf("orphelins : %v, %v ; attendu %v", mine(orphans), err, want)
	}
	if limited, err := store.Orphans(ctx, 2); err != nil || len(limited) != 2 {
		t.Errorf("orphelins, limite 2 : %v, %v", limited, err)
	}
	for user, exists := range map[string]bool{alive: true, gone: false} {
		snapshot, err := store.Snapshot(ctx, user, WeekStart(f.now))
		if err != nil || snapshot.AccountExists != exists || snapshot.State == nil || snapshot.State.XP == 0 || snapshot.WeeklyPoints != snapshot.State.XP {
			t.Errorf("lecture du joueur %s (compte présent : %v) : %+v, %v", user, exists, snapshot, err)
		}
	}
	// Projection d'un compte supprimé : abandonnée, données effacées, rien d'écrit.
	f.Store = store
	exec(t, `INSERT INTO derived_pending (user_id, kind) VALUES ($1::uuid, 'profile'), ($2::uuid, 'profile')`, gone, alive)
	exec(t, `UPDATE player_state SET best_streak = 4242 WHERE user_id IN ($1::uuid, $2::uuid)`, gone, alive)
	f.mirror.mu.Lock()
	delete(f.mirror.objects, gone)
	f.mirror.mu.Unlock()
	for _, user := range []string{gone, alive} {
		if err := f.Project(ctx, user); err != nil {
			t.Fatalf("projection de %s : %v", user, err)
		}
	}
	if _, copied := f.mirror.objects[gone]; copied || tableRows(t, gone) != "0 0 0 0" || f.boards.weekly[gone] != 0 {
		t.Errorf("compte supprimé après sa projection : reste %q, copie %v, classement %v", tableRows(t, gone), copied, f.boards.weekly[gone])
	}
	if f.mirror.objects[alive].BestStreak != 4242 || tableRows(t, alive) != "1 3 1 0" {
		t.Errorf("compte vivant après sa projection : copie %+v, lignes %q", f.mirror.objects[alive], tableRows(t, alive))
	}
	// Nettoyage périodique : les trois autres orphelins de ce test disparaissent.
	if _, err := f.PurgeOrphans(ctx); err != nil {
		t.Fatal(err)
	}
	for _, user := range []string{flagged, queued, started} {
		if got := tableRows(t, user); got != "0 0 0 0" {
			t.Errorf("orphelin %s après le nettoyage : %q", user, got)
		}
	}
	if tableRows(t, alive) != "1 3 1 0" {
		t.Errorf("compte vivant après le nettoyage : %q", tableRows(t, alive))
	}
}

// plantingStore valide, par une autre connexion, une rencontre « issued » du joueur juste
// avant la première insertion d'une demande : l'index unique refuse alors cette insertion.
type plantingStore struct {
	SQLStore
	once  *sync.Once
	plant func(userID string)
}

func (p plantingStore) Tx(ctx context.Context, fn func(tx Tx) error) error {
	return p.SQLStore.Tx(ctx, func(tx Tx) error { return fn(plantingTx{tx, p}) })
}

type plantingTx struct {
	Tx
	p plantingStore
}

func (t plantingTx) Insert(record Record) error {
	t.p.once.Do(func() { t.p.plant(record.UserID) })
	return t.Tx.Insert(record)
}

// Violation de l'index unique encounters_one_issued_per_user contre PostgreSQL : Insert
// rend ErrOpenEncounter, et la demande redélivre la rencontre apparue au lieu d'échouer.
func TestUniqueIndexViolationOnPostgres(t *testing.T) {
	f, store := onPostgres(t)
	ctx := context.Background()
	user, planted := newUser(t, f), newUser(t, f)
	f.Store = plantingStore{SQLStore: store, once: &sync.Once{}, plant: func(userID string) {
		exec(t, `INSERT INTO encounters (id, user_id, seed, wave, composition, issued_at, expires_at)
			VALUES ($1::uuid, $2::uuid, 4242, 1, '{"robots":[{"robot_id":1,"type":"SCOUT"}],"pickups":[]}', $3, $4)`, planted, userID, f.now, f.now.Add(time.Hour))
	}}
	out, err := f.call(t, f.HandleRequestEncounter, user, smallRoom)
	if err != nil || code(out) != "" || out["encounter_id"] != planted || show(out["seed"]) != "4242" {
		t.Fatalf("demande croisée par une insertion hors verrou : %v, %v ; attendu la rencontre %s redélivrée", out, err, planted)
	}
	if got := query(t, `SELECT count(*)::text FROM encounters WHERE user_id = $1::uuid`, user); got != "1" {
		t.Errorf("%s rencontre(s) pour le joueur, attendu 1", got)
	}
	// L'insertion elle-même : l'erreur est reconnue, une autre violation ne l'est pas.
	err = store.Tx(ctx, func(tx Tx) error {
		return tx.Insert(Record{ID: newUser(t, f), UserID: user, Seed: 1, Wave: 1, IssuedAt: f.now, ExpiresAt: f.now.Add(time.Hour), Status: StatusIssued})
	})
	if !errors.Is(err, ErrOpenEncounter) {
		t.Errorf("seconde rencontre « issued » : %v, attendu ErrOpenEncounter", err)
	}
	err = store.Tx(ctx, func(tx Tx) error {
		return tx.Insert(Record{ID: planted, UserID: newUser(t, f), Seed: 1, Wave: 1, IssuedAt: f.now, ExpiresAt: f.now.Add(time.Hour), Status: StatusIssued})
	})
	if err == nil || errors.Is(err, ErrOpenEncounter) {
		t.Errorf("identifiant de rencontre en double : %v, attendu une autre erreur", err)
	}
}

// Le propriétaire est contrôlé avant le verrou, contre PostgreSQL : lire la rencontre d'un
// autre ne la verrouille pas (son joueur peut la régler pendant ce temps) ; lire la sienne
// la verrouille.
func TestEncounterOfAnotherPlayerIsNotLockedOnPostgres(t *testing.T) {
	f, store := onPostgres(t)
	ctx := context.Background()
	owner, intruder := newUser(t, f), newUser(t, f)
	id, _ := f.request(t, owner)
	lockable := func() error {
		_, err := db.ExecContext(ctx, `SELECT 1 FROM encounters WHERE id = $1::uuid FOR UPDATE NOWAIT`, id)
		return err
	}
	err := store.Tx(ctx, func(tx Tx) error {
		if _, found, err := tx.Encounter(id, intruder); found || err != nil {
			t.Errorf("rencontre d'un autre : rendue %v, %v", found, err)
		}
		if err := lockable(); err != nil {
			t.Errorf("la rencontre est verrouillée par un joueur qui n'en est pas le propriétaire : %v", err)
		}
		if record, found, err := tx.Encounter(id, owner); !found || err != nil || record.UserID != owner {
			t.Errorf("rencontre de son joueur : %v, %v", found, err)
		}
		if err := lockable(); err == nil || !strings.Contains(err.Error(), "55P03") {
			t.Errorf("la rencontre lue par son joueur n'est pas verrouillée : %v", err)
		}
		return nil
	})
	if err != nil {
		t.Fatal(err)
	}
}

// Réclamations simultanées des projections d'un même joueur : chaque ligne est prise une
// seule fois.
func TestConcurrentClaimsShareTheRowsOnPostgres(t *testing.T) {
	f, store := onPostgres(t)
	ctx := context.Background()
	user := newUser(t, f)
	exec(t, `INSERT INTO derived_pending (user_id, kind) SELECT $1::uuid, k FROM unnest(ARRAY['profile', 'weekly', 'best_streak', 'weekly', 'profile']) AS k`, user)
	claims := make([]Claim, 40)
	var wg sync.WaitGroup
	for i := range claims {
		wg.Go(func() {
			claim, err := store.Claim(ctx, user)
			if err != nil {
				t.Errorf("réclamation n° %d : %v", i, err)
			}
			claims[i] = claim
		})
	}
	wg.Wait()
	var ids []int64
	for _, claim := range claims {
		ids = append(ids, claim.IDs...)
	}
	slices.Sort(ids)
	if len(ids) != 5 || len(slices.Compact(ids)) != 5 || query(t, `SELECT string_agg(DISTINCT attempts::text, ',') FROM derived_pending WHERE user_id = $1::uuid`, user) != "1" {
		t.Errorf("lignes réclamées : %v, attendu les 5 lignes une fois chacune", ids)
	}
	// La base est partagée : la file est rendue vide aux autres tests.
	if err := store.Release(ctx, Claim{IDs: ids}); err != nil {
		t.Fatal(err)
	}
}

// rpc_export_data contre PostgreSQL : les rencontres du joueur dans l'ordre, la cellule
// effacée absente, les points des rencontres terminées, et rien d'un autre joueur.
func TestExportDataOnPostgres(t *testing.T) {
	f, _ := onPostgres(t)
	user, open := f.playOnPostgres(t)
	other, otherOpen := f.playOnPostgres(t)
	f.Accounts = fakeAccounts{accounts: map[string]Account{user: {DisplayName: "Pseudo", Linked: []string{"device"}}}}
	// La cellule de la rencontre terminée est effacée, comme après 24 h.
	exec(t, `UPDATE encounters SET cell = NULL, composition = '{}' WHERE user_id = $1::uuid AND status = 'completed'`, user)
	body, err := rpc.Call(context.Background(), f.HandleExportData, user, "")
	if err != nil {
		t.Fatal(err)
	}
	points := query(t, `SELECT xp::text FROM player_state WHERE user_id = $1::uuid`, user)
	ids := strings.Split(query(t, `SELECT string_agg(id::text, ',' ORDER BY issued_at, id) FROM encounters WHERE user_id = $1::uuid`, user), ",")
	stamp := func(column, table, where string) string {
		return query(t, `SELECT to_char(`+column+` AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"') FROM `+table+` WHERE `+where, user)
	}
	// Chaque colonne lue en base se retrouve dans l'export (le test de bout en bout les
	// compare toutes) : ici, un échantillon de chaque table, valeurs relues en SQL.
	row := func(status string) string {
		return query(t, `SELECT concat_ws(' ', id, seed, wave, to_char(expires_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
			cell_kills_applied, result->>'summary_sha256') FROM encounters WHERE user_id = $1::uuid AND status = '`+status+`'`, user)
	}
	for status, fields := range map[string][]string{
		"completed": {`"status":"completed","points":` + points + `,"seed":`, `"cell_kills_applied":`, `"summary_sha256":"`},
		"rejected":  {`"status":"rejected","cell":"` + sampleCell + `","seed":`, `"composition":{"robots":`},
		"issued":    {`"status":"issued","cell":"` + sampleCell + `","seed":`},
	} {
		for _, value := range append(fields, strings.Fields(row(status))...) {
			if !strings.Contains(body, value) {
				t.Errorf("export sans %q pour la rencontre %s : %s", value, status, body)
			}
		}
	}
	flag := `"plausibility_flags":[{"rule":"` + query(t, `SELECT rule FROM plausibility_flags WHERE user_id = $1::uuid`, user) + `","created_at":"` +
		stamp("created_at", "plausibility_flags", "user_id = $1::uuid") + `","detail":`
	if len(ids) != 3 || ids[2] != open || !strings.Contains(body, flag) || !strings.Contains(body, `"updated_at":"`+stamp("updated_at", "player_state", "user_id = $1::uuid")) {
		t.Errorf("export : %s\nattendu %s", body, flag)
	}
	if strings.Contains(body, other) || strings.Contains(body, otherOpen) || strings.Count(body, `{"encounter_id"`) != 3 {
		t.Errorf("l'export contient les données d'un autre joueur : %s", body)
	}
	// Un joueur sans aucune ligne : listes vides, et toujours pas d'état créé.
	ghost := newUser(t, f)
	body, err = rpc.Call(context.Background(), f.HandleExportData, ghost, "")
	if err != nil || !strings.HasSuffix(body, `"encounters":[],"plausibility_flags":[],"leaderboard_records":[],"storage_objects":[]}`) || tableRows(t, ghost) != "0 0 0 0" {
		t.Errorf("export d'un joueur sans données : %s, %v, lignes %q", body, err, tableRows(t, ghost))
	}
}

// Tx.Account contre PostgreSQL, avec une table users comme celle de Nakama 3.42.0 (son
// pseudonyme est sous contrainte unique) : une suppression du compte attend la fin d'une
// transaction qui l'a pris, une transaction qui le prend pendant une suppression non
// validée l'attend puis le voit disparu. Une mise à jour d'une colonne sans index unique
// (nom affiché) n'est pas retenue ; un changement de pseudonyme l'est, comme la
// suppression, jusqu'à la fin de la transaction. Ensuite, aucun RPC n'écrit plus rien.
func TestAccountLockHoldsTheDeletionOnPostgres(t *testing.T) {
	f, _ := onPostgres(t)
	ctx := context.Background()
	exec(t, `CREATE SCHEMA accounts_lock; CREATE TABLE accounts_lock.users (id UUID PRIMARY KEY,
		username VARCHAR(128) CONSTRAINT users_username_key UNIQUE NOT NULL, display_name VARCHAR(255))`)
	t.Cleanup(func() { exec(t, `DROP SCHEMA accounts_lock CASCADE`) })
	accountsDB, err := sql.Open("pgx", hostDSN+"&search_path=accounts_lock,public")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = accountsDB.Close() })
	store := SQLStore{DB: accountsDB}
	f.Store = store
	user, other := newUser(t, f), newUser(t, f)
	renamer := newUser(t, f)
	exec(t, `INSERT INTO accounts_lock.users (id, username) VALUES ($1::uuid, 'joueur'), ($2::uuid, 'autre'), ($3::uuid, 'renomme')`, user, other, renamer)
	if exists, err := store.AccountExists(ctx, user); !exists || err != nil {
		t.Fatalf("AccountExists d'un compte présent : %v, %v", exists, err)
	}

	// Attente réelle d'un changement de pseudonyme derrière les RPC du module : 40 demandes
	// de rencontre, chacune lancée en même temps qu'un changement de pseudonyme.
	var longest time.Duration
	for i := range 40 {
		requested := make(chan error, 1)
		go func() { _, err := f.call(t, f.HandleRequestEncounter, renamer, smallRoom); requested <- err }()
		start := time.Now()
		exec(t, `UPDATE accounts_lock.users SET username = $2 WHERE id = $1::uuid`, renamer, fmt.Sprint("renomme-", i))
		longest = max(longest, time.Since(start))
		if err := <-requested; err != nil {
			t.Fatal(err)
		}
	}
	t.Logf("changement de pseudonyme pendant une demande de rencontre : attente la plus longue %v sur 40", longest.Round(time.Millisecond))

	// Une transaction tient le compte : la mise à jour du nom affiché passe ; le changement
	// de pseudonyme et la suppression attendent sa fin.
	holding, finish, held := make(chan struct{}), make(chan struct{}), make(chan error, 1)
	go func() {
		held <- store.Tx(ctx, func(tx Tx) error {
			if exists, err := tx.Account(user); !exists || err != nil {
				return fmt.Errorf("compte présent : %v, %w", exists, err)
			}
			close(holding)
			<-finish
			return nil
		})
	}()
	<-holding
	start := time.Now()
	if _, err := accountsDB.ExecContext(ctx, `UPDATE users SET display_name = 'nom affiché' WHERE id = $1::uuid`, user); err != nil {
		t.Fatalf("mise à jour du nom affiché : %v", err)
	}
	if took := time.Since(start); took > 200*time.Millisecond {
		t.Errorf("mise à jour du nom affiché retenue %v", took)
	}
	renamed, deleted := make(chan error, 1), make(chan error, 1)
	var renameWait time.Duration
	go func() {
		_, err := accountsDB.ExecContext(ctx, `UPDATE users SET username = 'pseudo' WHERE id = $1::uuid`, user)
		renameWait = time.Since(start)
		renamed <- err
	}()
	go func() {
		_, err := accountsDB.ExecContext(ctx, `DELETE FROM users WHERE id = $1::uuid`, user)
		deleted <- err
	}()
	const hold = 500 * time.Millisecond
	select {
	case err := <-renamed:
		t.Fatalf("le changement de pseudonyme n'a pas attendu la transaction qui tient le compte : %v", err)
	case err := <-deleted:
		t.Fatalf("la suppression n'a pas attendu la transaction qui tient le compte : %v", err)
	case <-time.After(hold):
	}
	close(finish)
	if err := errors.Join(<-held, <-renamed, <-deleted); err != nil {
		t.Fatal(err)
	}
	t.Logf("changement de pseudonyme retenu %v par une transaction tenue %v", renameWait.Round(time.Millisecond), hold)
	if renameWait < hold {
		t.Errorf("changement de pseudonyme fini après %v, avant la fin de la transaction (%v)", renameWait, hold)
	}

	// Suppression non validée : la transaction qui prend le compte l'attend, puis le voit disparu.
	deletion, err := accountsDB.BeginTx(ctx, nil)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := deletion.ExecContext(ctx, `DELETE FROM users WHERE id = $1::uuid`, other); err != nil {
		t.Fatal(err)
	}
	seen := make(chan bool, 1)
	go func() {
		_ = store.Tx(ctx, func(tx Tx) error {
			exists, err := tx.Account(other)
			seen <- exists || err != nil
			return err
		})
	}()
	select {
	case <-seen:
		t.Fatal("le compte a été lu sans attendre la suppression en cours")
	case <-time.After(300 * time.Millisecond):
	}
	if err := deletion.Commit(); err != nil {
		t.Fatal(err)
	}
	if present := <-seen; present {
		t.Error("compte vu présent après la validation de sa suppression")
	}

	// Plus de compte : aucun RPC n'écrit, tous rendent UNAUTHENTICATED.
	for _, gone := range []string{user, other} {
		for name, handler := range map[string]func(context.Context, string, []byte) (any, error){
			"demande": f.HandleRequestEncounter, "export": f.HandleExportData,
		} {
			payload := smallRoom
			if name == "export" {
				payload = `{}`
			}
			if out, err := f.call(t, handler, gone, payload); err != nil || code(out) != "UNAUTHENTICATED" {
				t.Errorf("%s pour un compte supprimé : %v, %v", name, out, err)
			}
		}
		if _, err := f.LoadState(ctx, gone); err == nil || tableRows(t, gone) != "0 0 0 0" {
			t.Errorf("état d'un compte supprimé : %v, lignes %q", err, tableRows(t, gone))
		}
		if exists, err := store.AccountExists(ctx, gone); exists || err != nil {
			t.Errorf("AccountExists d'un compte supprimé : %v, %v", exists, err)
		}
	}
}

// joinQueries tentent de retrouver la cellule d'une rencontre par cell_state. Chacune rend
// les cellules trouvées, séparées par des virgules :
//   - existence : une ligne dont la période recouvre la vie de la rencontre ;
//   - xmin : une ligne réécrite par la même transaction que la rencontre (la place
//     physique, ctid, n'a de sens que comparée avant et après : voir cellStateRows) ;
//   - compteurs : une ligne de la période de complétion dont les kills valent ceux de la
//     rencontre (cell_kills_applied ou kills du résultat).
var joinQueries = map[string]string{
	"existence": `SELECT COALESCE(string_agg(DISTINCT c.cell, ','), '') FROM encounters e JOIN cell_state c
		ON c.period_start < GREATEST(e.completed_at, e.expires_at) AND e.issued_at < c.period_start + interval '30 minutes'
		WHERE e.id = $1::uuid`,
	"xmin": `SELECT COALESCE(string_agg(DISTINCT c.cell, ','), '') FROM encounters e JOIN cell_state c
		ON c.xmin = e.xmin WHERE e.id = $1::uuid`,
	"compteurs": `SELECT COALESCE(string_agg(DISTINCT c.cell, ','), '') FROM encounters e
		JOIN cell_state c ON c.period_start <= e.completed_at AND e.completed_at < c.period_start + interval '30 minutes'
			AND c.kills_in_period IN (e.cell_kills_applied, (e.result->>'kills')::int)
		WHERE e.id = $1::uuid`,
}

// cellStateRows rend les lignes de cell_state du test, avec leurs kills, xmin et ctid.
func cellStateRows(t *testing.T) string {
	t.Helper()
	return query(t, `SELECT string_agg(cell || '=' || kills_in_period || ' ' || xmin::text || ' ' || ctid::text, ',' ORDER BY cell, period_start)
		FROM cell_state WHERE cell LIKE 'jointure-%'`)
}

// Issue #275 et ADR 0013 : ClearCells n'écrit pas dans cell_state (une réécriture la
// daterait du xmin de la rencontre effacée) ; la purge de cell_state, plus vieille d'une
// heure, en retire toute ligne de la vie de la rencontre. Après effacement et purge,
// aucune jointure (existence, xmin, compteurs) ne retrouve la cellule, et l'effacement
// laisse cell_state telle quelle (kills, xmin et ctid de chaque ligne).
func TestClearedCellCannotBeJoinedOnPostgres(t *testing.T) {
	f, store := onPostgres(t)
	ctx := context.Background()
	now := time.Date(2027, 4, 1, 12, 10, 0, 0, time.UTC)
	issued := now.Add(-25 * time.Hour)
	done := issued.Add(10 * time.Minute)
	id, legacy := newUser(t, f), newUser(t, f)
	exec(t, `INSERT INTO encounters (id, user_id, cell, seed, wave, composition, issued_at, expires_at, status, result, completed_at, cell_kills_applied)
		VALUES ($1::uuid, $2::uuid, 'jointure-cible', 1, 1, '{"robots":[]}', $3, $4, 'completed', '{"kills":4}', $5, 4)`,
		id, newUser(t, f), issued, issued.Add(time.Hour), done)
	// Rencontre dont la cellule a été effacée avant cette règle : cell_kills_applied gardé.
	exec(t, `INSERT INTO encounters (id, user_id, seed, wave, composition, issued_at, expires_at, status, result, completed_at, cell_kills_applied)
		VALUES ($1::uuid, $2::uuid, 1, 1, '{}', $3, $4, 'completed', '{"kills":3}', $5, 3)`,
		legacy, newUser(t, f), issued.Add(-5*time.Hour), issued.Add(-4*time.Hour), done.Add(-5*time.Hour))
	exec(t, `INSERT INTO cell_state (cell, period_start, threat_level, kills_in_period) VALUES
		('jointure-cible', $1, 3, 4), ('jointure-autre', $1, 2, 7), ('jointure-cible', $2, 2, 5), ('jointure-ancienne', $3, 2, 3)`,
		done.Truncate(30*time.Minute), now.Truncate(30*time.Minute), done.Add(-5*time.Hour).Truncate(30*time.Minute))
	for name, join := range joinQueries {
		if name == "xmin" {
			continue // lignes écrites par d'autres transactions : rien à trouver avant effacement
		}
		if found := query(t, join, id); !strings.Contains(found, "jointure-cible") {
			t.Fatalf("avant effacement, la jointure %s trouve %q : le test ne la reproduit pas", name, found)
		}
	}
	before := cellStateRows(t)
	if cleared, err := store.ClearCells(ctx, now.Add(-24*time.Hour)); err != nil || cleared < 2 {
		t.Fatalf("ClearCells : %d, %v", cleared, err)
	}
	if after := cellStateRows(t); after != before {
		t.Errorf("ClearCells a réécrit cell_state :\navant %s\naprès %s", before, after)
	}
	cells := &cell.Service{Store: cell.SQLStore{DB: db}, Now: func() time.Time { return now }, Config: cell.ConfigFrom(f.Balance, "sel-de-test")}
	if _, err := cells.Purge(ctx); err != nil {
		t.Fatal(err)
	}
	for _, encounter := range []string{id, legacy} {
		for name, join := range joinQueries {
			if found := query(t, join, encounter); found != "" {
				t.Errorf("après effacement et purge, la jointure %s retrouve la cellule %q", name, found)
			}
		}
		if row := query(t, `SELECT concat_ws(' ', cell IS NULL, cell_kills_applied IS NULL, composition = '{}'::jsonb) FROM encounters WHERE id = $1::uuid`, encounter); row != "t t t" {
			t.Errorf("rencontre effacée : cellule, kills appliqués, composition vides ? %s", row)
		}
	}
	// Seule la période en cours, que la menace relit, reste.
	if kept := query(t, `SELECT string_agg(cell || '=' || kills_in_period, ',' ORDER BY cell, period_start) FROM cell_state WHERE cell LIKE 'jointure-%'`); kept != "jointure-cible=5" {
		t.Errorf("cell_state après purge : %s, attendu jointure-cible=5", kept)
	}
}
