package encounter

import (
	"context"
	"database/sql"
	"encoding/json"
	"fmt"
	"time"
)

// Store est l'accès aux tables encounters et plausibility_flags.
type Store interface {
	// Issue enregistre la rencontre, sauf si le joueur en a déjà reçu limit ou plus depuis
	// since : issued est alors faux et rien n'est écrit. Le compte et l'insertion sont
	// atomiques pour un même joueur.
	Issue(ctx context.Context, record Record, since time.Time, limit int) (issued bool, err error)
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
