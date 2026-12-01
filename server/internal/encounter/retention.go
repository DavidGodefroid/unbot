package encounter

import (
	"context"
	"errors"
	"fmt"
	"time"
)

// Sweep est la tâche de rétention des rencontres (docs/spec.md, section 6, « Localisation »
// et « Contrôles de vraisemblance »), à lancer régulièrement :
//
//   - une rencontre encore « issued » après son expiration (encounter_ttl_minutes, une
//     heure) passe à « expired » ;
//   - la cellule d'une rencontre est effacée de la table quand elle a plus de
//     cell_retention_hours (24 h) : aucun historique de déplacement n'est conservé.
//
// Les durées viennent de balance/progression.json. Les deux passes sont indépendantes :
// l'échec de l'une n'empêche pas l'autre.
func (s *Service) Sweep(ctx context.Context) (expired, cleared int64, err error) {
	now := s.Now().UTC()
	retention := time.Duration(s.Balance.Progression.Plausibility.CellRetentionHours) * time.Hour
	expired, expireErr := s.Store.Expire(ctx, now)
	if expireErr != nil {
		expireErr = fmt.Errorf("encounter: expiration : %w", expireErr)
	}
	cleared, clearErr := s.Store.ClearCells(ctx, now.Add(-retention))
	if clearErr != nil {
		clearErr = fmt.Errorf("encounter: effacement des cellules : %w", clearErr)
	}
	return expired, cleared, errors.Join(expireErr, clearErr)
}

// Expire implémente Store.
func (s SQLStore) Expire(ctx context.Context, now time.Time) (int64, error) {
	result, err := s.DB.ExecContext(ctx,
		`UPDATE encounters SET status = 'expired' WHERE status = 'issued' AND expires_at < $1`, now.UTC())
	if err != nil {
		return 0, err
	}
	return result.RowsAffected()
}

// ClearCells implémente Store.
func (s SQLStore) ClearCells(ctx context.Context, issuedBefore time.Time) (int64, error) {
	result, err := s.DB.ExecContext(ctx,
		`UPDATE encounters SET cell = NULL WHERE cell IS NOT NULL AND issued_at < $1`, issuedBefore.UTC())
	if err != nil {
		return 0, err
	}
	return result.RowsAffected()
}
