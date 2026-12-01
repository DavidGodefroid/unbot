package encounter

import (
	"context"
	"database/sql"
	"encoding/json"
	"errors"
	"fmt"
	"time"
)

// Écritures dérivées d'une rencontre terminée, notées en attente dans son résultat
// (clés booléennes de encounters.result) tant qu'elles n'ont pas été faites.
const (
	taskBoards = "boards_pending" // classements : points de la semaine, meilleure série
	taskCell   = "cell_pending"   // kills crédités à la cellule
)

// Ref désigne une rencontre et le joueur à qui elle a été délivrée.
type Ref struct {
	ID, UserID string
}

// Derived est une rencontre terminée dont une écriture dérivée reste à faire.
type Derived struct {
	Ref
	Cell     string // vide : sans cellule, ou cellule effacée après 24 h
	IssuedAt time.Time
	Result   []byte // colonne result
}

// Store est l'accès aux tables encounters et plausibility_flags.
type Store interface {
	// Issue délivre une rencontre au joueur, d'un bloc et à l'abri de ses autres demandes :
	//
	//   - s'il en a déjà reçu limit ou plus depuis since, issued est faux et rien n'est écrit ;
	//   - ses rencontres encore « issued » sont fermées : « completed » avec leur résultat
	//     pour celles de credited (créditées dans le profil, fermeture restée en suspens),
	//     « expired » pour les autres, rendues dans abandoned ;
	//   - build compose la rencontre, en sachant si une autre vient d'être abandonnée,
	//     et elle est enregistrée.
	Issue(ctx context.Context, userID string, since time.Time, limit int, credited map[string][]byte,
		build func(abandoned bool) (Record, error)) (issued bool, abandoned []string, err error)
	// Get rend la rencontre ; found est faux si elle n'existe pas.
	Get(ctx context.Context, id string) (record Record, found bool, err error)
	// Close fait passer la rencontre de « issued » à status et écrit son résultat (nil :
	// aucun). closed est faux, et rien ne change, si elle n'est plus « issued » : de deux
	// appels simultanés, un seul réussit. Une rencontre « expired » peut encore passer à
	// « completed » : son crédit, déjà dans le profil, a croisé son abandon.
	Close(ctx context.Context, id, status string, result []byte) (closed bool, err error)
	// Reject fait passer la rencontre de « issued » à « rejected » et ajoute une ligne à
	// plausibility_flags, datée de at, dans une même transaction : l'un ne va pas sans
	// l'autre. rejected est faux, et rien n'est écrit, si elle n'est plus « issued ».
	// failures compte les lignes du joueur créées après since, celle-ci comprise.
	Reject(ctx context.Context, ref Ref, rule string, detail []byte, at, since time.Time) (rejected bool, failures int, err error)
	// Overdue rend au plus limit rencontres en solo encore « issued » et échues avant now,
	// les plus anciennes d'abord : à régler dans le profil du joueur, puis à fermer.
	Overdue(ctx context.Context, now time.Time, limit int) ([]Ref, error)
	// ExpireStale fait passer à « expired », sans régler aucun profil, les rencontres
	// d'escouade échues avant now et les rencontres en solo échues avant staleBefore.
	// Rend leur nombre.
	ExpireStale(ctx context.Context, now, staleBefore time.Time) (int64, error)
	// ClearCells efface la cellule des rencontres délivrées avant issuedBefore, et leur
	// composition, qui en dérive par le niveau de menace. Rend leur nombre.
	ClearCells(ctx context.Context, issuedBefore time.Time) (int64, error)
	// Pending rend au plus limit rencontres terminées dont une écriture dérivée reste à
	// faire, les plus anciennes d'abord ; userID vide : tous les joueurs.
	Pending(ctx context.Context, userID string, limit int) ([]Derived, error)
	// Claim retire la marque task du résultat de la rencontre. claimed est faux si elle
	// n'y est plus : de deux appels simultanés, un seul fait l'écriture dérivée.
	Claim(ctx context.Context, id, task string) (claimed bool, err error)
	// Restore remet la marque task : l'écriture dérivée a échoué, elle reste à faire.
	Restore(ctx context.Context, id, task string) error
	// Flagged rend les joueurs qui ont au moins failures lignes de plausibility_flags
	// créées après since.
	Flagged(ctx context.Context, since time.Time, failures int) ([]string, error)
}

// SQLStore lit et écrit les tables de server/migrations/.
type SQLStore struct {
	DB *sql.DB
}

// Issue implémente Store. Les demandes d'un même joueur sont mises en file par un verrou
// consultatif de transaction : deux demandes simultanées ne peuvent ni passer toutes les
// deux sous la limite, ni laisser deux rencontres « issued ». Le compte se fait en SQL sur
// encounters (index encounters_user_issued).
func (s SQLStore) Issue(ctx context.Context, userID string, since time.Time, limit int, credited map[string][]byte,
	build func(abandoned bool) (Record, error),
) (bool, []string, error) {
	tx, err := s.DB.BeginTx(ctx, nil)
	if err != nil {
		return false, nil, err
	}
	defer func() { _ = tx.Rollback() }()
	if _, err := tx.ExecContext(ctx, `SELECT pg_advisory_xact_lock(hashtextextended($1::text, 0))`, userID); err != nil {
		return false, nil, fmt.Errorf("verrou du joueur : %w", err)
	}
	var count int
	if err := tx.QueryRowContext(ctx,
		`SELECT count(*) FROM encounters WHERE user_id = $1::uuid AND issued_at > $2`, userID, since.UTC()).Scan(&count); err != nil {
		return false, nil, fmt.Errorf("compte des demandes : %w", err)
	}
	if count >= limit {
		return false, nil, nil
	}
	open, err := queryStrings(ctx, tx, `SELECT id::text FROM encounters WHERE user_id = $1::uuid AND status = 'issued' ORDER BY issued_at`, userID)
	if err != nil {
		return false, nil, fmt.Errorf("rencontres en cours : %w", err)
	}
	var abandoned []string
	for _, id := range open {
		status, result := StatusExpired, sql.NullString{}
		if credit, found := credited[id]; found {
			status, result = StatusCompleted, sql.NullString{String: string(credit), Valid: true}
		} else {
			abandoned = append(abandoned, id)
		}
		if _, err := tx.ExecContext(ctx, `UPDATE encounters SET status = $2, result = $3::jsonb WHERE id = $1::uuid`, id, status, result); err != nil {
			return false, nil, fmt.Errorf("fermeture de %s : %w", id, err)
		}
	}
	record, err := build(len(abandoned) > 0)
	if err != nil {
		return false, nil, err
	}
	composition, err := json.Marshal(record.Composition)
	if err != nil {
		return false, nil, err
	}
	var cell sql.NullString
	if record.Cell != "" {
		cell = sql.NullString{String: record.Cell, Valid: true}
	}
	if _, err := tx.ExecContext(ctx,
		`INSERT INTO encounters (id, user_id, cell, seed, wave, composition, issued_at, expires_at, status)
		 VALUES ($1::uuid, $2::uuid, $3, $4, $5, $6::jsonb, $7, $8, $9)`,
		record.ID, userID, cell, int64(record.Seed), record.Wave, string(composition), //nolint:gosec // graine inférieure à 2^63
		record.IssuedAt.UTC(), record.ExpiresAt.UTC(), record.Status); err != nil {
		return false, nil, fmt.Errorf("insertion : %w", err)
	}
	return true, abandoned, tx.Commit()
}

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

// Get implémente Store.
func (s SQLStore) Get(ctx context.Context, id string) (Record, bool, error) {
	record := Record{ID: id}
	var seed int64
	var composition string
	err := s.DB.QueryRowContext(ctx,
		`SELECT COALESCE(user_id::text, ''), COALESCE(cell, ''), seed, wave, composition::text, issued_at, expires_at, status
		 FROM encounters WHERE id = $1::uuid`, id).
		Scan(&record.UserID, &record.Cell, &seed, &record.Wave, &composition, &record.IssuedAt, &record.ExpiresAt, &record.Status)
	if errors.Is(err, sql.ErrNoRows) {
		return Record{}, false, nil
	}
	if err != nil {
		return Record{}, false, err
	}
	record.Seed = uint64(seed) //nolint:gosec // graine inférieure à 2^63
	if err := json.Unmarshal([]byte(composition), &record.Composition); err != nil {
		return Record{}, false, fmt.Errorf("composition de %s illisible : %w", id, err)
	}
	return record, true, nil
}

// Close implémente Store : la clause sur l'état fait de la fermeture une mise à jour
// conditionnelle, que PostgreSQL n'accorde qu'à un seul de deux appels simultanés.
func (s SQLStore) Close(ctx context.Context, id, status string, result []byte) (bool, error) {
	value := sql.NullString{String: string(result), Valid: result != nil}
	updated, err := s.DB.ExecContext(ctx,
		`UPDATE encounters SET status = $2, result = $3::jsonb
		 WHERE id = $1::uuid AND (status = 'issued' OR (status = 'expired' AND $2 = 'completed'))`, id, status, value)
	if err != nil {
		return false, err
	}
	rows, err := updated.RowsAffected()
	return rows == 1, err
}

// Reject implémente Store.
func (s SQLStore) Reject(ctx context.Context, ref Ref, rule string, detail []byte, at, since time.Time) (bool, int, error) {
	tx, err := s.DB.BeginTx(ctx, nil)
	if err != nil {
		return false, 0, err
	}
	defer func() { _ = tx.Rollback() }()
	updated, err := tx.ExecContext(ctx, `UPDATE encounters SET status = 'rejected' WHERE id = $1::uuid AND status = 'issued'`, ref.ID)
	if err != nil {
		return false, 0, err
	}
	if rows, err := updated.RowsAffected(); err != nil || rows != 1 {
		return false, 0, err
	}
	if _, err := tx.ExecContext(ctx,
		`INSERT INTO plausibility_flags (user_id, rule, detail, created_at) VALUES ($1::uuid, $2, $3::jsonb, $4)`,
		ref.UserID, rule, string(detail), at.UTC()); err != nil {
		return false, 0, err
	}
	var failures int
	if err := tx.QueryRowContext(ctx,
		`SELECT count(*) FROM plausibility_flags WHERE user_id = $1::uuid AND created_at > $2`,
		ref.UserID, since.UTC()).Scan(&failures); err != nil {
		return false, 0, err
	}
	return true, failures, tx.Commit()
}

// Flagged implémente Store.
func (s SQLStore) Flagged(ctx context.Context, since time.Time, failures int) ([]string, error) {
	return queryStrings(ctx, s.DB,
		`SELECT user_id::text FROM plausibility_flags WHERE created_at > $1 GROUP BY user_id HAVING count(*) >= $2`, since.UTC(), failures)
}
