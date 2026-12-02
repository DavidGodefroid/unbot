package encounter

import (
	"context"
	"errors"
	"fmt"
	"slices"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/leaderboard"
)

// projectors borne les applications de projections en cours à la fois. Chacune tient une
// transaction ouverte (Store.Derive) pendant que Nakama prend d'autres connexions pour
// écrire : sans borne, une rafale de complétions épuiserait les connexions à la base.
const projectors = 8

// drainBatch borne les joueurs qu'une passe de rattrapage traite.
const drainBatch = 500

// WeekStart rend le début de la semaine de classement qui contient t : lundi à 00:00 UTC
// (annexe A), l'instant où le classement hebdomadaire de Nakama repart de zéro.
func WeekStart(t time.Time) time.Time {
	t = t.UTC()
	day := time.Date(t.Year(), t.Month(), t.Day(), 0, 0, 0, 0, time.UTC)
	return day.AddDate(0, 0, -((int(day.Weekday()) + 6) % 7))
}

// Project applique les projections en attente d'un joueur : classement de la semaine,
// classement de la meilleure série, copie du profil dans le stockage Nakama.
//
// Ce sont des projections, pas des incréments : chaque valeur écrite est recalculée à
// partir de SQL au moment d'écrire. Le score de la semaine est la somme des points des
// rencontres « completed » du joueur depuis lundi 00:00 UTC ; la meilleure série est
// player_state.best_streak ; l'objet de profil est une copie de player_state. Un compte
// exclu des classements, ou sans point, n'y a pas de ligne : elle est retirée. Appliquer
// une projection deux fois, ou en retard, donne donc le même résultat, et c'est ce qui
// permet de la refaire tant qu'elle n'a pas abouti : une ligne de derived_pending n'est
// retirée que par la transaction qui l'a appliquée (Store.Derive).
//
// Semaine. La somme porte sur la semaine en cours à l'instant de l'écriture : un
// rattrapage qui passe après lundi 00:00 écrit le score de la nouvelle semaine (aucune
// ligne s'il est nul), jamais celui de la précédente. Si la semaine change pendant
// l'écriture, elle est refaite.
func (s *Service) Project(ctx context.Context, userID string) error {
	s.slotsOnce.Do(func() { s.slots = make(chan struct{}, projectors) })
	select {
	case s.slots <- struct{}{}:
		defer func() { <-s.slots }()
	case <-ctx.Done():
		return fmt.Errorf("encounter: projections de %s : %w", userID, ctx.Err())
	}
	err := s.Store.Derive(ctx, userID, func(d Derivation) error {
		kinds := d.Kinds()
		for {
			week := WeekStart(s.Now())
			state, weekly, err := d.Read(week)
			if err != nil {
				return fmt.Errorf("lecture : %w", err)
			}
			if state == nil { // jamais créé : rien à projeter
				return nil
			}
			bestStreak := state.BestStreak
			if state.ExcludedFromLeaderboards {
				weekly, bestStreak = 0, 0
			}
			var errs []error
			if slices.Contains(kinds, KindProfile) {
				errs = append(errs, s.Mirror.WriteProfile(ctx, state))
			}
			if slices.Contains(kinds, KindWeekly) {
				errs = append(errs, s.Boards.Write(ctx, leaderboard.Weekly, userID, weekly))
			}
			if slices.Contains(kinds, KindBestStreak) {
				errs = append(errs, s.Boards.Write(ctx, leaderboard.BestStreak, userID, bestStreak))
			}
			if err := errors.Join(errs...); err != nil {
				return err
			}
			if !slices.Contains(kinds, KindWeekly) || WeekStart(s.Now()).Equal(week) {
				return nil
			}
		}
	})
	if err != nil {
		return fmt.Errorf("encounter: projections de %s : %w", userID, err)
	}
	return nil
}

// project applique les projections d'un joueur à la fin d'un RPC. Un échec ne change pas
// la réponse : ce qui fait foi est validé, et la file garde la projection pour Drain.
func (s *Service) project(ctx context.Context, userID string) {
	if err := s.Project(ctx, userID); err != nil {
		s.Warn("projections en attente, à rattraper : %v", err)
	}
}

// Drain rattrape les projections restées dans la file : celles qu'un RPC n'a pas pu
// appliquer (panne de Nakama, arrêt du serveur juste après la validation). À lancer
// régulièrement. Rend le nombre de joueurs traités.
func (s *Service) Drain(ctx context.Context) (int, error) {
	users, err := s.Store.PendingUsers(ctx, drainBatch)
	if err != nil {
		return 0, fmt.Errorf("encounter: file des projections : %w", err)
	}
	var errs []error
	done := 0
	for _, userID := range users {
		if err := s.Project(ctx, userID); err != nil {
			errs = append(errs, err)
			continue
		}
		done++
	}
	return done, errors.Join(errs...)
}
