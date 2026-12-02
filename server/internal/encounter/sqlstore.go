package encounter

import (
	"context"
	"database/sql"
	"encoding/json"
	"errors"
	"fmt"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/cell"
	"github.com/davidgodefroid/unbot/server/internal/profile"
)

// SQLStore lit et écrit les tables de server/migrations/.
type SQLStore struct {
	DB *sql.DB
}

// Tx implémente Store. Niveau d'isolation par défaut de PostgreSQL (READ COMMITTED) :
// chaque requête voit ce qui est validé à son début, et une ligne verrouillée par
// FOR UPDATE est relue après l'attente du verrou.
func (s SQLStore) Tx(ctx context.Context, fn func(tx Tx) error) error {
	accounts, err := s.usersTable(ctx)
	if err != nil {
		return err
	}
	tx, err := s.DB.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer func() { _ = tx.Rollback() }()
	if err := fn(sqlTx{ctx: ctx, tx: tx, accounts: accounts}); err != nil {
		return err
	}
	return tx.Commit()
}

// sqlTx implémente Tx. Le contexte est celui de la transaction : il vit et meurt avec elle.
// accounts dit si la table users de Nakama est dans la base.
type sqlTx struct {
	ctx      context.Context
	tx       *sql.Tx
	accounts bool
}

// Account implémente Tx. FOR KEY SHARE est le verrou de ligne le plus faible qui retienne
// un DELETE. Il retient aussi toute mise à jour qui change une colonne d'un index unique
// de users : pseudonyme, e-mail, custom_id, identifiants des comptes liés (Apple, Google,
// etc.). Celles-là attendent la validation, comme la suppression ; les autres (nom
// affiché, métadonnées, date de mise à jour) passent. L'attente est le reste de la
// transaction du module : mesurée à 2 ms au plus sur 40 changements de pseudonyme lancés
// pendant une demande de rencontre (TestAccountLockHoldsTheDeletionOnPostgres) ; quand la
// base est lente, bornée par settleTimeout (7 s) pour la transaction d'un RPC, et par le
// délai de la tâche pour celle de l'expiration (Sweep). En READ COMMITTED, une ligne
// supprimée pendant l'attente du verrou n'est pas rendue.
func (t sqlTx) Account(userID string) (bool, error) {
	if !t.accounts {
		return true, nil
	}
	var one int
	err := t.tx.QueryRowContext(t.ctx, `SELECT 1 FROM users WHERE id = $1::uuid FOR KEY SHARE`, userID).Scan(&one)
	if errors.Is(err, sql.ErrNoRows) {
		return false, nil
	}
	return err == nil, err
}

// AccountExists implémente Store.
func (s SQLStore) AccountExists(ctx context.Context, userID string) (bool, error) {
	if present, err := s.usersTable(ctx); err != nil || !present {
		return true, err
	}
	var exists bool
	err := s.DB.QueryRowContext(ctx, `SELECT EXISTS (SELECT 1 FROM users WHERE id = $1::uuid)`, userID).Scan(&exists)
	return exists, err
}

const recordColumns = `id::text, COALESCE(user_id::text, ''), COALESCE(cell, ''), seed, wave, composition::text,
	issued_at, expires_at, status, result::text`

const stateColumns = `xp, streak_kills, streak_score, streak_groups, loaned_weapons::text, best_streak, total_kills,
	excluded_from_leaderboards`

// scanRecord lit une ligne de recordColumns ; found est faux s'il n'y en a pas.
func scanRecord(row *sql.Row) (Record, bool, error) {
	var record Record
	var seed int64
	var composition string
	var result sql.NullString
	err := row.Scan(&record.ID, &record.UserID, &record.Cell, &seed, &record.Wave, &composition,
		&record.IssuedAt, &record.ExpiresAt, &record.Status, &result)
	if errors.Is(err, sql.ErrNoRows) {
		return Record{}, false, nil
	}
	if err != nil {
		return Record{}, false, err
	}
	record.Seed = uint64(seed) //nolint:gosec // graine inférieure à 2^63
	if result.Valid {
		record.Result = []byte(result.String)
	}
	if err := json.Unmarshal([]byte(composition), &record.Composition); err != nil {
		return Record{}, false, fmt.Errorf("composition de %s illisible : %w", record.ID, err)
	}
	return record, true, nil
}

// Encounter implémente Tx. Le propriétaire est dans la clause WHERE : FOR UPDATE ne
// verrouille que les lignes rendues, jamais la rencontre d'un autre joueur.
func (t sqlTx) Encounter(id, ownerID string) (Record, bool, error) {
	return scanRecord(t.tx.QueryRowContext(t.ctx, `SELECT `+recordColumns+` FROM encounters
		WHERE id = $1::uuid AND ($2 = '' OR user_id::text = $2) FOR UPDATE`, id, ownerID))
}

func (t sqlTx) Issued(userID string, lock bool) (Record, bool, error) {
	query := `SELECT ` + recordColumns + ` FROM encounters WHERE user_id = $1::uuid AND status = 'issued'`
	if lock {
		query += ` FOR UPDATE`
	}
	return scanRecord(t.tx.QueryRowContext(t.ctx, query, userID))
}

// Player implémente Tx. La ligne est lue et verrouillée d'abord : le cas courant ne fait
// aucune écriture. Sinon elle est insérée avec ON CONFLICT DO NOTHING, qui attend la fin
// d'une insertion concurrente, puis relue : de deux premiers appels simultanés, un seul
// la crée et l'autre attend son tour.
func (t sqlTx) Player(userID string) (*profile.State, bool, error) {
	const read = `SELECT ` + stateColumns + ` FROM player_state WHERE user_id = $1::uuid FOR UPDATE`
	state, err := scanState(t.tx.QueryRowContext(t.ctx, read, userID), userID)
	if state != nil || err != nil {
		return state, false, err
	}
	inserted, err := t.tx.ExecContext(t.ctx, `INSERT INTO player_state (user_id) VALUES ($1::uuid) ON CONFLICT (user_id) DO NOTHING`, userID)
	if err != nil {
		return nil, false, err
	}
	rows, err := inserted.RowsAffected()
	if err != nil {
		return nil, false, err
	}
	state, err = scanState(t.tx.QueryRowContext(t.ctx, read, userID), userID)
	if err == nil && state == nil {
		err = fmt.Errorf("player_state de %s introuvable après son insertion", userID)
	}
	return state, rows == 1, err
}

// scanState lit une ligne de stateColumns ; l'état est nil s'il n'y en a pas.
func scanState(row *sql.Row, userID string) (*profile.State, error) {
	state := &profile.State{UserID: userID}
	var loaned string
	err := row.Scan(&state.XP, &state.Streak.Kills, &state.Streak.Score, &state.Streak.Groups, &loaned,
		&state.BestStreak, &state.TotalKills, &state.ExcludedFromLeaderboards)
	if errors.Is(err, sql.ErrNoRows) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	if err := json.Unmarshal([]byte(loaned), &state.LoanedWeapons); err != nil {
		return nil, fmt.Errorf("armes prêtées de %s illisibles : %w", userID, err)
	}
	if len(state.LoanedWeapons) == 0 {
		state.LoanedWeapons = nil
	}
	return state, nil
}

func (t sqlTx) SavePlayer(state *profile.State) error {
	loaned := []byte("[]") // jamais « null » : la colonne est un tableau JSON
	if len(state.LoanedWeapons) > 0 {
		var err error
		if loaned, err = json.Marshal(state.LoanedWeapons); err != nil {
			return err
		}
	}
	return t.one(`UPDATE player_state SET xp = $2, streak_kills = $3, streak_score = $4, streak_groups = $5,
		loaned_weapons = $6::jsonb, best_streak = $7, total_kills = $8, excluded_from_leaderboards = $9, updated_at = now()
		WHERE user_id = $1::uuid`,
		state.UserID, state.XP, state.Streak.Kills, state.Streak.Score, state.Streak.Groups, string(loaned),
		state.BestStreak, state.TotalKills, state.ExcludedFromLeaderboards)
}

// one exécute une mise à jour qui doit toucher exactement une ligne.
func (t sqlTx) one(query string, args ...any) error {
	updated, err := t.tx.ExecContext(t.ctx, query, args...)
	if err != nil {
		return err
	}
	rows, err := updated.RowsAffected()
	if err == nil && rows != 1 {
		err = fmt.Errorf("%d ligne(s) mise(s) à jour, attendu 1", rows)
	}
	return err
}

func (t sqlTx) IssuedSince(userID string, since time.Time) (int, error) {
	var count int
	err := t.tx.QueryRowContext(t.ctx,
		`SELECT count(*) FROM encounters WHERE user_id = $1::uuid AND issued_at > $2`, userID, since.UTC()).Scan(&count)
	return count, err
}

// uniqueViolation est le SQLSTATE d'une violation d'unicité ; oneIssuedIndex est l'index
// de server/migrations/0003 qui interdit deux rencontres « issued » au même joueur.
const (
	uniqueViolation = "23505"
	oneIssuedIndex  = "encounters_one_issued_per_user"
)

func (t sqlTx) Insert(record Record) error {
	composition, err := json.Marshal(record.Composition)
	if err != nil {
		return err
	}
	var cellValue sql.NullString
	if record.Cell != "" {
		cellValue = sql.NullString{String: record.Cell, Valid: true}
	}
	_, err = t.tx.ExecContext(t.ctx,
		`INSERT INTO encounters (id, user_id, cell, seed, wave, composition, issued_at, expires_at, status)
		 VALUES ($1::uuid, $2::uuid, $3, $4, $5, $6::jsonb, $7, $8, $9)`,
		record.ID, record.UserID, cellValue, int64(record.Seed), record.Wave, string(composition), //nolint:gosec // graine inférieure à 2^63
		record.IssuedAt.UTC(), record.ExpiresAt.UTC(), record.Status)
	var failure interface{ SQLState() string }
	if errors.As(err, &failure) && failure.SQLState() == uniqueViolation && strings.Contains(err.Error(), oneIssuedIndex) {
		return fmt.Errorf("%w : %w", ErrOpenEncounter, err)
	}
	return err
}

// InsertSquad implémente Tx. ON CONFLICT : un règlement rejoué ne crée rien.
func (t sqlTx) InsertSquad(record Record, completedAt time.Time, cellKills int) (bool, error) {
	composition, err := json.Marshal(record.Composition)
	if err != nil {
		return false, err
	}
	var cellValue sql.NullString
	if record.Cell != "" {
		cellValue = sql.NullString{String: record.Cell, Valid: true}
	}
	applied := sql.NullInt64{Int64: int64(cellKills), Valid: cellKills > 0}
	result, err := t.tx.ExecContext(t.ctx,
		`INSERT INTO encounters (id, user_id, match_id, cell, seed, wave, composition, issued_at, expires_at, status,
		   result, completed_at, cell_kills_applied)
		 VALUES ($1::uuid, $2::uuid, $3, $4, $5, $6, $7::jsonb, $8, $9, 'completed', $10::jsonb, $11, $12)
		 ON CONFLICT (id) DO NOTHING`,
		record.ID, record.UserID, record.MatchID, cellValue, int64(record.Seed), record.Wave, string(composition), //nolint:gosec // graine inférieure à 2^63
		record.IssuedAt.UTC(), record.ExpiresAt.UTC(), string(record.Result), completedAt.UTC(), applied)
	if err != nil {
		return false, err
	}
	rows, err := result.RowsAffected()
	return rows == 1, err
}

// Close implémente Tx. La clause sur l'état est une garde : aucune écriture ne peut
// changer une rencontre déjà réglée.
func (t sqlTx) Close(id, status string, result []byte, at time.Time, cellKills int) error {
	var value sql.NullString
	var completedAt sql.NullTime
	var applied sql.NullInt64
	if status == StatusCompleted {
		value = sql.NullString{String: string(result), Valid: true}
		completedAt = sql.NullTime{Time: at.UTC(), Valid: true}
		applied = sql.NullInt64{Int64: int64(cellKills), Valid: cellKills > 0}
	}
	return t.one(`UPDATE encounters SET status = $2, result = $3::jsonb, completed_at = $4, cell_kills_applied = $5
		WHERE id = $1::uuid AND status = 'issued'`, id, status, value, completedAt, applied)
}

func (t sqlTx) Flag(userID, rule string, detail []byte, at, since time.Time) (int, error) {
	if _, err := t.tx.ExecContext(t.ctx,
		`INSERT INTO plausibility_flags (user_id, rule, detail, created_at) VALUES ($1::uuid, $2, $3::jsonb, $4)`,
		userID, rule, string(detail), at.UTC()); err != nil {
		return 0, err
	}
	var failures int
	err := t.tx.QueryRowContext(t.ctx,
		`SELECT count(*) FROM plausibility_flags WHERE user_id = $1::uuid AND created_at > $2`, userID, since.UTC()).Scan(&failures)
	return failures, err
}

func (t sqlTx) Enqueue(userID string, kinds ...string) error {
	for _, kind := range kinds {
		if _, err := t.tx.ExecContext(t.ctx, `INSERT INTO derived_pending (user_id, kind) VALUES ($1::uuid, $2)`, userID, kind); err != nil {
			return err
		}
	}
	return nil
}

func (t sqlTx) Cells() cell.Store { return cell.SQLStore{DB: t.tx} }

// queryer est la partie commune de *sql.DB et de *sql.Tx.
type queryer interface {
	QueryContext(ctx context.Context, query string, args ...any) (*sql.Rows, error)
}

// queryStrings rend la première colonne, textuelle, de chaque ligne.
func queryStrings(ctx context.Context, q queryer, query string, args ...any) ([]string, error) {
	rows, err := q.QueryContext(ctx, query, args...)
	if err != nil {
		return nil, err
	}
	defer func() { _ = rows.Close() }()
	var out []string
	for rows.Next() {
		var value string
		if err := rows.Scan(&value); err != nil {
			return nil, err
		}
		out = append(out, value)
	}
	return out, rows.Err()
}

// Overdue implémente Store (index partiel encounters_issued_expires).
func (s SQLStore) Overdue(ctx context.Context, now time.Time, limit int) ([]OverdueEncounter, error) {
	rows, err := s.DB.QueryContext(ctx, `SELECT id::text, COALESCE(user_id::text, '') FROM encounters
		WHERE status = 'issued' AND expires_at < $1 ORDER BY expires_at LIMIT $2`, now.UTC(), limit)
	if err != nil {
		return nil, err
	}
	defer func() { _ = rows.Close() }()
	var out []OverdueEncounter
	for rows.Next() {
		var e OverdueEncounter
		if err := rows.Scan(&e.ID, &e.UserID); err != nil {
			return nil, err
		}
		out = append(out, e)
	}
	return out, rows.Err()
}

// ClearCells implémente Store. Une rencontre sans cellule (localisation refusée) n'a rien
// qui en dérive : sa menace est la valeur par défaut.
//
// Ce qui permettrait de retrouver la cellule effacée en joignant cell_state (gardée
// plusieurs jours) part avec elle, dans la même instruction :
//   - cell_kills_applied, égal aux kills ajoutés à la ligne de cell_state de la période ;
//   - kills_in_period des lignes de cell_state de cette cellule jusqu'à la fin de la
//     rencontre : le nombre de kills du résultat, joint à la période de complétion, la
//     désignerait. Ces lignes ont alors près de 24 h ; la menace ne relit que la période
//     précédente. Une rencontre dont la cellule a déjà été effacée sans ces deux
//     colonnes (avant cette règle) remet à zéro les lignes de toutes les cellules
//     jusqu'à sa fin.
//
// Verrous : la rencontre, puis les lignes de cell_state, comme la complétion.
func (s SQLStore) ClearCells(ctx context.Context, issuedBefore time.Time) (int64, error) {
	result, err := s.DB.ExecContext(ctx, `
		WITH old AS (
			SELECT id, cell, GREATEST(completed_at, expires_at) AS until FROM encounters
			WHERE (cell IS NOT NULL OR cell_kills_applied IS NOT NULL) AND issued_at < $1
			FOR UPDATE
		), scrubbed AS (
			UPDATE cell_state AS c SET kills_in_period = 0 FROM old
			WHERE c.kills_in_period <> 0 AND c.period_start <= old.until AND (old.cell IS NULL OR c.cell = old.cell)
		)
		UPDATE encounters AS e SET cell = NULL, composition = '{}'::jsonb, cell_kills_applied = NULL
		FROM old WHERE e.id = old.id`, issuedBefore.UTC())
	if err != nil {
		return 0, err
	}
	return result.RowsAffected()
}

// retryDelaySQL est le report de la prochaine tentative d'une ligne réclamée, selon le
// nombre d'essais déjà faits : 15 s, 30 s, 1 min… plafonné à 15 min. Le premier report est
// aussi le bail de l'application en cours : il dépasse projectTimeout.
const retryDelaySQL = `make_interval(secs => LEAST(900, 15 * power(2, LEAST(attempts, 6))))`

// PendingUsers implémente Store. Un joueur est en échec si l'une de ses lignes, due ou
// non, a déjà été réclamée : noter une nouvelle projection ne le remet pas parmi ceux qui
// n'ont jamais échoué. Deux lectures qui s'arrêtent dès qu'elles ont trouvé : par la clé
// primaire à rebours pour les joueurs qui n'ont jamais échoué, par derived_pending_due
// pour les autres, seulement s'il en faut encore ; l'existence d'une ligne réclamée se lit
// par derived_pending_user. Avec oldest, la première lecture seule, par la clé primaire
// dans l'ordre. Une lecture passe les lignes déjà réclamées qui sont du côté où elle
// commence (les réclamations récentes ou les plus anciennes) : son coût croît avec elles,
// pas avec la file.
func (s SQLStore) PendingUsers(ctx context.Context, limit int, skip []string, oldest bool) ([]Pending, error) {
	const due = `d.next_attempt_at <= now() AND d.user_id <> ALL(string_to_array($2, ',')::uuid[])`
	const failed = `EXISTS (SELECT 1 FROM derived_pending f WHERE f.user_id = d.user_id AND f.attempts > 0)`
	type lane struct {
		failed bool
		query  string
	}
	untried := lane{false, `SELECT d.user_id::text FROM derived_pending d WHERE ` + due + ` AND d.attempts = 0 AND NOT ` + failed + `
		ORDER BY d.id DESC LIMIT $1`}
	lanes := []lane{untried, {true, `SELECT d.user_id::text FROM derived_pending d WHERE ` + due + ` AND ` + failed + `
		ORDER BY d.next_attempt_at, d.id LIMIT $1`}}
	if oldest {
		lanes = []lane{{false, strings.Replace(untried.query, "d.id DESC", "d.id", 1)}}
	}
	var out []Pending
	seen := map[string]bool{}
	for _, lane := range lanes {
		if len(out) >= limit {
			break
		}
		users, err := queryStrings(ctx, s.DB, lane.query, limit, strings.Join(skip, ","))
		if err != nil {
			return nil, err
		}
		for _, userID := range users {
			if !seen[userID] && len(out) < limit {
				seen[userID] = true
				out = append(out, Pending{UserID: userID, Failed: lane.failed})
			}
		}
	}
	return out, nil
}

// Claim implémente Store : une seule requête, validée à son retour. De deux réclamations
// simultanées du même joueur, la seconde attend le verrou de ligne, relit l'échéance
// repoussée par la première et ne prend pas la ligne.
func (s SQLStore) Claim(ctx context.Context, userID string) (Claim, error) {
	rows, err := s.DB.QueryContext(ctx, `UPDATE derived_pending SET attempts = attempts + 1, next_attempt_at = now() + `+retryDelaySQL+`
		WHERE user_id = $1::uuid AND next_attempt_at <= now() RETURNING id, kind`, userID)
	if err != nil {
		return Claim{}, err
	}
	defer func() { _ = rows.Close() }()
	var claim Claim
	for rows.Next() {
		var id int64
		var kind string
		if err := rows.Scan(&id, &kind); err != nil {
			return Claim{}, err
		}
		claim.IDs = append(claim.IDs, id)
		claim.Kinds = append(claim.Kinds, kind)
	}
	slices.Sort(claim.Kinds)
	claim.Kinds = slices.Compact(claim.Kinds)
	return claim, rows.Err()
}

// Release implémente Store.
func (s SQLStore) Release(ctx context.Context, claim Claim) error {
	if len(claim.IDs) == 0 {
		return nil
	}
	ids := make([]string, len(claim.IDs))
	for i, id := range claim.IDs {
		ids[i] = strconv.FormatInt(id, 10)
	}
	_, err := s.DB.ExecContext(ctx, `DELETE FROM derived_pending WHERE id = ANY(string_to_array($1, ',')::bigint[])`, strings.Join(ids, ","))
	return err
}

// Snapshot implémente Store. Une seule requête : l'état et la somme viennent du même
// instantané (index partiel encounters_user_completed).
func (s SQLStore) Snapshot(ctx context.Context, userID string, weekStart time.Time) (Snapshot, error) {
	account := "true"
	if present, err := s.usersTable(ctx); err != nil {
		return Snapshot{}, err
	} else if present {
		account = "EXISTS (SELECT 1 FROM users WHERE users.id = u.id)"
	}
	var snapshot Snapshot
	var hasState bool
	var loaned string
	state := &profile.State{UserID: userID}
	err := s.DB.QueryRowContext(ctx, `SELECT `+account+`, p.user_id IS NOT NULL,
			COALESCE(p.xp, 0), COALESCE(p.streak_kills, 0), COALESCE(p.streak_score, 0), COALESCE(p.streak_groups, 0),
			COALESCE(p.loaned_weapons::text, '[]'), COALESCE(p.best_streak, 0), COALESCE(p.total_kills, 0),
			COALESCE(p.excluded_from_leaderboards, false),
			(SELECT COALESCE(sum((result->'output'->>'points')::bigint), 0) FROM encounters
			 WHERE user_id = u.id AND status = 'completed' AND completed_at >= $2)
		FROM (SELECT $1::uuid AS id) AS u LEFT JOIN player_state AS p ON p.user_id = u.id`, userID, weekStart.UTC()).
		Scan(&snapshot.AccountExists, &hasState, &state.XP, &state.Streak.Kills, &state.Streak.Score, &state.Streak.Groups, &loaned,
			&state.BestStreak, &state.TotalKills, &state.ExcludedFromLeaderboards, &snapshot.WeeklyPoints)
	if err != nil || !hasState {
		return snapshot, err
	}
	if err := json.Unmarshal([]byte(loaned), &state.LoanedWeapons); err != nil {
		return Snapshot{}, fmt.Errorf("armes prêtées de %s illisibles : %w", userID, err)
	}
	if len(state.LoanedWeapons) == 0 {
		state.LoanedWeapons = nil
	}
	snapshot.State = state
	return snapshot, nil
}

// usersTables retient les bases où la table users a été vue.
var usersTables sync.Map

// usersTable dit si la table des comptes de Nakama (users) est dans la base. Elle y est
// toujours en service, où Nakama et le jeu partagent la base ; elle ne manque que dans
// une base de test sans Nakama, où aucun compte ne peut alors être dit supprimé. Le jeu
// ne fait que la lire.
func (s SQLStore) usersTable(ctx context.Context) (bool, error) {
	if _, seen := usersTables.Load(s.DB); seen {
		return true, nil
	}
	var present bool
	err := s.DB.QueryRowContext(ctx, `SELECT to_regclass('users') IS NOT NULL`).Scan(&present)
	if present {
		usersTables.Store(s.DB, true)
	}
	return present, err
}

// PurgePlayer implémente Store. Ordre des verrous du paquet : les rencontres, puis le
// joueur. Chaque suppression attend la fin d'une transaction qui tient une de ses lignes
// (un règlement en cours va à son terme, puis ce qu'il a écrit est effacé), et chaque
// requête voit ce qui est validé à son début : les rencontres sont donc reprises après
// l'attente du verrou du joueur, sans attendre cette fois (SKIP LOCKED) pour ne pas
// croiser l'ordre des verrous. Ce qu'un appel encore en vol écrirait après cette
// transaction est repris par Orphans.
func (s SQLStore) PurgePlayer(ctx context.Context, userID string) (int64, error) {
	tx, err := s.DB.BeginTx(ctx, nil)
	if err != nil {
		return 0, err
	}
	defer func() { _ = tx.Rollback() }()
	var total int64
	for _, statement := range []string{
		`DELETE FROM encounters WHERE user_id = $1::uuid`,
		`DELETE FROM player_state WHERE user_id = $1::uuid`,
		`DELETE FROM encounters WHERE id IN (SELECT id FROM encounters WHERE user_id = $1::uuid FOR UPDATE SKIP LOCKED)`,
		`DELETE FROM plausibility_flags WHERE user_id = $1::uuid`,
		`DELETE FROM derived_pending WHERE user_id = $1::uuid`,
	} {
		result, err := tx.ExecContext(ctx, statement, userID)
		if err != nil {
			return 0, err
		}
		rows, err := result.RowsAffected()
		if err != nil {
			return 0, err
		}
		total += rows
	}
	return total, tx.Commit()
}

// Orphans implémente Store. Sans table users (base de test sans Nakama), rien n'est
// orphelin.
func (s SQLStore) Orphans(ctx context.Context, limit int) ([]string, error) {
	if present, err := s.usersTable(ctx); err != nil || !present {
		return nil, err
	}
	return queryStrings(ctx, s.DB, `SELECT o.user_id::text FROM (
			SELECT user_id FROM player_state UNION SELECT user_id FROM encounters WHERE user_id IS NOT NULL
			UNION SELECT user_id FROM plausibility_flags UNION SELECT user_id FROM derived_pending) AS o
		WHERE NOT EXISTS (SELECT 1 FROM users WHERE users.id = o.user_id) ORDER BY 1 LIMIT $1`, limit)
}
