package cell

import (
	"context"
	"database/sql"
	"errors"
	"fmt"
	"time"
)

// SQLStore lit et écrit la table cell_state (server/migrations/0001_init.sql).
type SQLStore struct {
	DB *sql.DB
}

// Kills implémente Store.
func (s SQLStore) Kills(ctx context.Context, cell string, periodStart time.Time) (int, error) {
	var kills int
	err := s.DB.QueryRowContext(ctx,
		`SELECT kills_in_period FROM cell_state WHERE cell = $1 AND period_start = $2`,
		cell, periodStart.UTC()).Scan(&kills)
	if errors.Is(err, sql.ErrNoRows) {
		return 0, nil
	}
	return kills, err
}

// Ensure implémente Store. La ligne est lue d'abord : le cas courant, une cellule déjà
// visitée pendant la période, ne fait aucune écriture. Sinon elle est insérée avec
// ON CONFLICT DO NOTHING, qui attend la fin d'une insertion concurrente sans jamais
// réécrire la ligne, puis relue : deux appels simultanés reçoivent la même valeur.
func (s SQLStore) Ensure(ctx context.Context, cell string, periodStart time.Time, threatLevel int) (int, error) {
	const read = `SELECT threat_level FROM cell_state WHERE cell = $1 AND period_start = $2`
	var stored int
	err := s.DB.QueryRowContext(ctx, read, cell, periodStart.UTC()).Scan(&stored)
	if !errors.Is(err, sql.ErrNoRows) {
		return stored, err
	}
	if _, err := s.DB.ExecContext(ctx,
		`INSERT INTO cell_state (cell, period_start, threat_level) VALUES ($1, $2, $3)
		 ON CONFLICT (cell, period_start) DO NOTHING`,
		cell, periodStart.UTC(), threatLevel); err != nil {
		return 0, err
	}
	err = s.DB.QueryRowContext(ctx, read, cell, periodStart.UTC()).Scan(&stored)
	return stored, err
}

// AddKills implémente Store.
func (s SQLStore) AddKills(ctx context.Context, cell string, periodStart time.Time, kills int) error {
	result, err := s.DB.ExecContext(ctx,
		`UPDATE cell_state SET kills_in_period = kills_in_period + $3 WHERE cell = $1 AND period_start = $2`,
		cell, periodStart.UTC(), kills)
	if err != nil {
		return err
	}
	rows, err := result.RowsAffected()
	if err == nil && rows != 1 {
		err = fmt.Errorf("cell_state : %d ligne mise à jour pour %s, attendu 1", rows, cell)
	}
	return err
}

// PurgeBefore implémente Store.
func (s SQLStore) PurgeBefore(ctx context.Context, cutoff time.Time) (int64, error) {
	result, err := s.DB.ExecContext(ctx, `DELETE FROM cell_state WHERE period_start < $1`, cutoff.UTC())
	if err != nil {
		return 0, err
	}
	return result.RowsAffected()
}
