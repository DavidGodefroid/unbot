package encounter

import (
	"context"
	"errors"
	"fmt"
	"time"
)

// sweepBatch borne les rencontres échues qu'une passe de rétention traite : le reste
// attend la passe suivante.
const sweepBatch = 500

// Sweep est la tâche de rétention des rencontres (docs/spec.md, section 6), à lancer
// régulièrement :
//
//   - une rencontre encore « issued » après son échéance (encounter_ttl_minutes, une
//     heure) n'a pas été complétée : c'est un abandon. Elle passe à « expired » et la
//     série de son joueur se termine, dans une même transaction (expire) ;
//   - la cellule d'une rencontre et sa composition sont effacées quand elle a plus de
//     cell_retention_hours (24 h) : aucun historique de déplacement n'est conservé ;
//   - les projections restées dans la file sont rattrapées (Drain).
//
// Les durées viennent de balance/progression.json. Les passes sont indépendantes :
// l'échec de l'une n'empêche pas les autres.
func (s *Service) Sweep(ctx context.Context) (expired, cleared int64, err error) {
	now := s.Now().UTC()
	overdue, expireErr := s.Store.Overdue(ctx, now, sweepBatch)
	for _, e := range overdue {
		done, err := s.expire(ctx, e, now)
		if err != nil {
			expireErr = errors.Join(expireErr, fmt.Errorf("rencontre %s : %w", e.ID, err))
		}
		if done {
			expired++
		}
	}
	if expireErr != nil {
		expireErr = fmt.Errorf("encounter: expiration : %w", expireErr)
	}
	retention := time.Duration(s.Balance.Progression.Plausibility.CellRetentionHours) * time.Hour
	cleared, clearErr := s.Store.ClearCells(ctx, now.Add(-retention))
	if clearErr != nil {
		clearErr = fmt.Errorf("encounter: effacement des cellules : %w", clearErr)
	}
	_, drainErr := s.Drain(ctx)
	return expired, cleared, errors.Join(expireErr, clearErr, drainErr)
}

// expire règle une rencontre échue. Même ordre de verrous que les RPC : le compte du
// joueur, la rencontre, relue sous son verrou (une complétion ou une demande a pu la
// régler entre-temps), puis le joueur. Une rencontre d'escouade n'a pas de joueur : elle
// passe seulement à « expired ». Celle d'un compte supprimé n'est pas touchée : rien
// n'est recréé pour lui, et le nettoyage des joueurs sans compte l'efface.
func (s *Service) expire(ctx context.Context, e OverdueEncounter, now time.Time) (expired bool, err error) {
	err = s.Store.Tx(ctx, func(tx Tx) error {
		expired = false
		if e.UserID != "" {
			if exists, err := tx.Account(e.UserID); err != nil || !exists {
				return err
			}
		}
		record, found, err := tx.Encounter(e.ID, "")
		if err != nil || !found || record.Status != StatusIssued || !now.After(record.ExpiresAt) || record.UserID != e.UserID {
			return err
		}
		if record.UserID != "" {
			state, _, err := tx.Player(record.UserID)
			if err != nil {
				return err
			}
			state.EndStreak()
			if err := tx.SavePlayer(state); err != nil {
				return err
			}
			if err := tx.Enqueue(record.UserID, KindProfile); err != nil {
				return err
			}
		}
		expired = true
		return tx.Close(e.ID, StatusExpired, nil, now, 0)
	})
	return expired && err == nil, err
}
