package encounter

import (
	"context"
	"database/sql"
	"encoding/json"
	"errors"
	"fmt"
	"time"
)

// Store est l'accès aux tables encounters et plausibility_flags.
type Store interface {
	// Issue enregistre la rencontre, sauf si le joueur en a déjà reçu limit ou plus depuis
	// since : issued est alors faux et rien n'est écrit. Le compte et l'insertion sont
	// atomiques pour un même joueur.
	Issue(ctx context.Context, record Record, since time.Time, limit int) (issued bool, err error)
	// Get rend la rencontre ; found est faux si elle n'existe pas.
	Get(ctx context.Context, id string) (record Record, found bool, err error)
	// Close fait passer la rencontre de « issued » à status. closed est faux, et rien ne
	// change, si elle n'est plus « issued » : de deux appels simultanés, un seul réussit.
	Close(ctx context.Context, id, status string) (closed bool, err error)
	// Reopen remet à « issued » une rencontre « completed » dont le résultat n'a pas été
	// écrit : le crédit a échoué après la fermeture.
	Reopen(ctx context.Context, id string) error
	// SetResult écrit le résultat (JSON) d'une rencontre fermée.
	SetResult(ctx context.Context, id string, result []byte) error
	// Flag ajoute une ligne à plausibility_flags, datée de at, et rend le nombre de
	// lignes du joueur créées après since, celle-ci comprise.
	Flag(ctx context.Context, userID, rule string, detail []byte, at, since time.Time) (failures int, err error)
	// Expire fait passer à « expired » les rencontres « issued » échues avant now et rend leur nombre.
	Expire(ctx context.Context, now time.Time) (int64, error)
	// ClearCells efface la cellule des rencontres délivrées avant issuedBefore et rend leur nombre.
	ClearCells(ctx context.Context, issuedBefore time.Time) (int64, error)
}

// SQLStore lit et écrit les tables de server/migrations/.
type SQLStore struct {
	DB *sql.DB
}

// Issue implémente Store. Les demandes d'un même joueur sont mises en file par un verrou
// consultatif de transaction : deux demandes simultanées ne peuvent pas passer toutes les
// deux sous la limite. Le compte se fait en SQL sur encounters (index encounters_user_issued).
func (s SQLStore) Issue(ctx context.Context, record Record, since time.Time, limit int) (bool, error) {
	composition, err := json.Marshal(record.Composition)
	if err != nil {
		return false, err
	}
	tx, err := s.DB.BeginTx(ctx, nil)
	if err != nil {
		return false, err
	}
	defer func() { _ = tx.Rollback() }()
	if _, err := tx.ExecContext(ctx, `SELECT pg_advisory_xact_lock(hashtextextended($1::text, 0))`, record.UserID); err != nil {
		return false, fmt.Errorf("verrou du joueur : %w", err)
	}
	var count int
	if err := tx.QueryRowContext(ctx,
		`SELECT count(*) FROM encounters WHERE user_id = $1::uuid AND issued_at > $2`,
		record.UserID, since.UTC()).Scan(&count); err != nil {
		return false, fmt.Errorf("compte des demandes : %w", err)
	}
	if count >= limit {
		return false, nil
	}
	var cell sql.NullString
	if record.Cell != "" {
		cell = sql.NullString{String: record.Cell, Valid: true}
	}
	if _, err := tx.ExecContext(ctx,
		`INSERT INTO encounters (id, user_id, cell, seed, wave, composition, issued_at, expires_at, status)
		 VALUES ($1::uuid, $2::uuid, $3, $4, $5, $6::jsonb, $7, $8, $9)`,
		record.ID, record.UserID, cell, int64(record.Seed), record.Wave, string(composition), //nolint:gosec // graine inférieure à 2^63
		record.IssuedAt.UTC(), record.ExpiresAt.UTC(), record.Status); err != nil {
		return false, fmt.Errorf("insertion : %w", err)
	}
	return true, tx.Commit()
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

// Close implémente Store : la clause « status = 'issued' » fait de la fermeture une mise
// à jour conditionnelle, que PostgreSQL n'accorde qu'à un seul de deux appels simultanés.
func (s SQLStore) Close(ctx context.Context, id, status string) (bool, error) {
	result, err := s.DB.ExecContext(ctx,
		`UPDATE encounters SET status = $2 WHERE id = $1::uuid AND status = 'issued'`, id, status)
	if err != nil {
		return false, err
	}
	rows, err := result.RowsAffected()
	return rows == 1, err
}

// Reopen implémente Store.
func (s SQLStore) Reopen(ctx context.Context, id string) error {
	_, err := s.DB.ExecContext(ctx,
		`UPDATE encounters SET status = 'issued' WHERE id = $1::uuid AND status = 'completed' AND result IS NULL`, id)
	return err
}

// SetResult implémente Store.
func (s SQLStore) SetResult(ctx context.Context, id string, result []byte) error {
	_, err := s.DB.ExecContext(ctx, `UPDATE encounters SET result = $2::jsonb WHERE id = $1::uuid`, id, string(result))
	return err
}

// Flag implémente Store.
func (s SQLStore) Flag(ctx context.Context, userID, rule string, detail []byte, at, since time.Time) (int, error) {
	if _, err := s.DB.ExecContext(ctx,
		`INSERT INTO plausibility_flags (user_id, rule, detail, created_at) VALUES ($1::uuid, $2, $3::jsonb, $4)`,
		userID, rule, string(detail), at.UTC()); err != nil {
		return 0, err
	}
	var failures int
	err := s.DB.QueryRowContext(ctx,
		`SELECT count(*) FROM plausibility_flags WHERE user_id = $1::uuid AND created_at > $2`,
		userID, since.UTC()).Scan(&failures)
	return failures, err
}
