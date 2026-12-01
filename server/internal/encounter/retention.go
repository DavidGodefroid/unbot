package encounter

import (
	"context"
	"errors"
	"fmt"
	"time"
)

// sweepBatch borne ce qu'une passe de rétention traite de chaque sorte : le reste attend
// la passe suivante.
const sweepBatch = 500

// abandonGiveUp est le temps pendant lequel la tâche de rétention essaie de régler une
// rencontre échue dans le profil de son joueur avant de la fermer d'office : passé ce
// délai, le profil n'est plus joignable (compte supprimé), et la ligne ne doit pas
// revenir à chaque passe.
const abandonGiveUp = 24 * time.Hour

// Sweep est la tâche de rétention des rencontres (docs/spec.md, section 6), à lancer
// régulièrement :
//
//   - une rencontre encore « issued » après son expiration (encounter_ttl_minutes, une
//     heure) est abandonnée : elle passe à « expired » et termine la série du joueur,
//     comme une mort ;
//   - les écritures dérivées restées en attente (classements, kills de cellule) sont
//     rattrapées ;
//   - la cellule d'une rencontre et sa composition sont effacées quand elle a plus de
//     cell_retention_hours (24 h) : aucun historique de déplacement n'est conservé ;
//   - un compte qui a atteint le nombre d'échecs de vraisemblance dans la fenêtre est
//     exclu des classements si une panne l'avait empêché, et ses lignes retirées tant que
//     le retrait n'a pas abouti.
//
// Les durées viennent de balance/progression.json. Les passes sont indépendantes :
// l'échec de l'une n'empêche pas les autres.
func (s *Service) Sweep(ctx context.Context) (expired, cleared int64, err error) {
	now := s.Now().UTC()
	limits := s.Balance.Progression.Plausibility
	overdue, expireErr := s.Store.Overdue(ctx, now, sweepBatch)
	for _, ref := range overdue {
		if s.abandon(ctx, ref) {
			expired++
		}
	}
	// Ce qui n'a pas pu être réglé en abandonGiveUp, et les rencontres d'escouade.
	stale, staleErr := s.Store.ExpireStale(ctx, now, now.Add(-abandonGiveUp))
	expired += stale
	if expireErr = errors.Join(expireErr, staleErr); expireErr != nil {
		expireErr = fmt.Errorf("encounter: expiration : %w", expireErr)
	}
	pending, pendingErr := s.Store.Pending(ctx, "", sweepBatch)
	if pendingErr != nil {
		pendingErr = fmt.Errorf("encounter: écritures dérivées en attente : %w", pendingErr)
	}
	for _, derived := range pending {
		stored, err := s.Profiles.Load(ctx, derived.UserID)
		if err != nil {
			s.Warn("écritures dérivées de la rencontre %s non rattrapées : %v", derived.ID, err)
			continue
		}
		s.derive(ctx, derived, stored.ExcludedFromLeaderboards)
	}
	cleared, clearErr := s.Store.ClearCells(ctx, now.Add(-time.Duration(limits.CellRetentionHours)*time.Hour))
	if clearErr != nil {
		clearErr = fmt.Errorf("encounter: effacement des cellules : %w", clearErr)
	}
	flagged, flaggedErr := s.Store.Flagged(ctx, now.Add(-time.Duration(limits.FailureWindowHours)*time.Hour), limits.FailuresBeforeExclusion)
	if flaggedErr != nil {
		flaggedErr = fmt.Errorf("encounter: comptes signalés : %w", flaggedErr)
	}
	for _, userID := range flagged {
		if _, err := s.forfeit(ctx, userID, nil, true); err != nil {
			s.Warn("exclusion de %s non vérifiée : %v", userID, err)
		}
	}
	return expired, cleared, errors.Join(expireErr, pendingErr, clearErr, flaggedErr)
}

// ExpireStale implémente Store.
func (s SQLStore) ExpireStale(ctx context.Context, now, staleBefore time.Time) (int64, error) {
	result, err := s.DB.ExecContext(ctx,
		`UPDATE encounters SET status = 'expired'
		 WHERE status = 'issued' AND ((user_id IS NULL AND expires_at < $1) OR expires_at < $2)`, now.UTC(), staleBefore.UTC())
	if err != nil {
		return 0, err
	}
	return result.RowsAffected()
}

// Overdue implémente Store.
func (s SQLStore) Overdue(ctx context.Context, now time.Time, limit int) ([]Ref, error) {
	rows, err := s.DB.QueryContext(ctx,
		`SELECT id::text, user_id::text FROM encounters
		 WHERE status = 'issued' AND expires_at < $1 AND user_id IS NOT NULL ORDER BY expires_at LIMIT $2`, now.UTC(), limit)
	if err != nil {
		return nil, err
	}
	defer func() { _ = rows.Close() }()
	var refs []Ref
	for rows.Next() {
		var ref Ref
		if err := rows.Scan(&ref.ID, &ref.UserID); err != nil {
			return nil, err
		}
		refs = append(refs, ref)
	}
	return refs, rows.Err()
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

// Pending implémente Store (index partiel encounters_derived_pending).
func (s SQLStore) Pending(ctx context.Context, userID string, limit int) ([]Derived, error) {
	rows, err := s.DB.QueryContext(ctx,
		`SELECT id::text, user_id::text, COALESCE(cell, ''), issued_at, result::text FROM encounters
		 WHERE status = 'completed' AND (jsonb_exists(result, 'boards_pending') OR jsonb_exists(result, 'cell_pending'))
		   AND user_id IS NOT NULL AND ($1 = '' OR user_id::text = $1)
		 ORDER BY issued_at LIMIT $2`, userID, limit)
	if err != nil {
		return nil, err
	}
	defer func() { _ = rows.Close() }()
	var pending []Derived
	for rows.Next() {
		var derived Derived
		var result string
		if err := rows.Scan(&derived.ID, &derived.UserID, &derived.Cell, &derived.IssuedAt, &result); err != nil {
			return nil, err
		}
		derived.Result = []byte(result)
		pending = append(pending, derived)
	}
	return pending, rows.Err()
}

// Claim implémente Store : mise à jour conditionnelle, accordée à un seul appel.
func (s SQLStore) Claim(ctx context.Context, id, task string) (bool, error) {
	updated, err := s.DB.ExecContext(ctx,
		`UPDATE encounters SET result = result - $2::text WHERE id = $1::uuid AND jsonb_exists(result, $2::text)`, id, task)
	if err != nil {
		return false, err
	}
	rows, err := updated.RowsAffected()
	return rows == 1, err
}

// Restore implémente Store.
func (s SQLStore) Restore(ctx context.Context, id, task string) error {
	_, err := s.DB.ExecContext(ctx,
		`UPDATE encounters SET result = result || jsonb_build_object($2::text, true) WHERE id = $1::uuid AND result IS NOT NULL`, id, task)
	return err
}
