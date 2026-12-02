package encounter

import (
	"context"
	"database/sql"
	"encoding/json"
	"errors"
	"fmt"
	"slices"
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
	tx, err := s.DB.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer func() { _ = tx.Rollback() }()
	if err := fn(sqlTx{ctx: ctx, tx: tx}); err != nil {
		return err
	}
	return tx.Commit()
}

// sqlTx implémente Tx. Le contexte est celui de la transaction : il vit et meurt avec elle.
type sqlTx struct {
	ctx context.Context
	tx  *sql.Tx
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

func (t sqlTx) Encounter(id string) (Record, bool, error) {
	return scanRecord(t.tx.QueryRowContext(t.ctx, `SELECT `+recordColumns+` FROM encounters WHERE id = $1::uuid FOR UPDATE`, id))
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
	return err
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
func (s SQLStore) Overdue(ctx context.Context, now time.Time, limit int) ([]string, error) {
	return queryStrings(ctx, s.DB,
		`SELECT id::text FROM encounters WHERE status = 'issued' AND expires_at < $1 ORDER BY expires_at LIMIT $2`, now.UTC(), limit)
}

// ClearCells implémente Store. Une rencontre sans cellule (localisation refusée) n'a rien
// qui en dérive : sa menace est la valeur par défaut.
func (s SQLStore) ClearCells(ctx context.Context, issuedBefore time.Time) (int64, error) {
	result, err := s.DB.ExecContext(ctx,
		`UPDATE encounters SET cell = NULL, composition = '{}'::jsonb WHERE cell IS NOT NULL AND issued_at < $1`, issuedBefore.UTC())
	if err != nil {
		return 0, err
	}
	return result.RowsAffected()
}

// PendingUsers implémente Store.
func (s SQLStore) PendingUsers(ctx context.Context, limit int) ([]string, error) {
	return queryStrings(ctx, s.DB, `SELECT user_id::text FROM derived_pending GROUP BY user_id ORDER BY min(id) LIMIT $1`, limit)
}

// Derive implémente Store. Tout se passe dans une transaction qui reste ouverte pendant
// que fn écrit hors de la base (classements, stockage Nakama) :
//
//   - un verrou consultatif de transaction, par joueur, met en file les applications
//     d'un même joueur : aucune ne peut écrire une valeur plus ancienne après une autre ;
//   - les lignes de la file sont supprimées d'abord. Une transaction de règlement dont la
//     ligne est supprimée ici était validée avant : les lectures de fn, faites ensuite, la
//     voient. Une ligne ajoutée après la suppression reste pour l'application suivante ;
//   - si fn échoue, ou si le serveur s'arrête, la suppression est annulée : la file
//     garde ses lignes et la projection sera refaite.
func (s SQLStore) Derive(ctx context.Context, userID string, fn func(d Derivation) error) error {
	tx, err := s.DB.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer func() { _ = tx.Rollback() }()
	if _, err := tx.ExecContext(ctx, `SELECT pg_advisory_xact_lock(hashtextextended('unbot.derived:' || $1::text, 0))`, userID); err != nil {
		return fmt.Errorf("verrou des projections : %w", err)
	}
	kinds, err := queryStrings(ctx, tx, `DELETE FROM derived_pending WHERE user_id = $1::uuid RETURNING kind`, userID)
	if err != nil {
		return err
	}
	if len(kinds) == 0 {
		return nil
	}
	slices.Sort(kinds)
	if err := fn(sqlDerivation{ctx: ctx, tx: tx, userID: userID, kinds: slices.Compact(kinds)}); err != nil {
		return err
	}
	return tx.Commit()
}

type sqlDerivation struct {
	ctx    context.Context
	tx     *sql.Tx
	userID string
	kinds  []string
}

func (d sqlDerivation) Kinds() []string { return d.kinds }

// Read implémente Derivation (index partiel encounters_user_completed).
func (d sqlDerivation) Read(weekStart time.Time) (*profile.State, int64, error) {
	state, err := scanState(d.tx.QueryRowContext(d.ctx, `SELECT `+stateColumns+` FROM player_state WHERE user_id = $1::uuid`, d.userID), d.userID)
	if err != nil {
		return nil, 0, err
	}
	var weekly int64
	err = d.tx.QueryRowContext(d.ctx,
		`SELECT COALESCE(sum((result->'output'->>'points')::bigint), 0) FROM encounters
		 WHERE user_id = $1::uuid AND status = 'completed' AND completed_at >= $2`, d.userID, weekStart.UTC()).Scan(&weekly)
	return state, weekly, err
}
