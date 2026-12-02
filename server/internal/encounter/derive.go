package encounter

import (
	"context"
	"errors"
	"fmt"
	"reflect"
	"slices"
	"sync"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/leaderboard"
)

// projectors borne les applications de projections en cours à la fois : chacune fait
// écrire Nakama, qui prend ses propres connexions à la base.
const projectors = 8

// drainBatch borne les joueurs lus à la fois dans la file par une passe de rattrapage,
// drainRounds le nombre de lectures d'une passe, drainWorkers les joueurs servis à la fois.
const (
	drainBatch   = 500
	drainRounds  = 20
	drainWorkers = 4
)

// projectTimeout borne une application de projections, attente d'une place comprise :
// un appel à Nakama qui ne répond pas (ligne de stockage verrouillée, base saturée) est
// abandonné, et la ligne de la file, déjà repoussée par Store.Claim, sera reprise. Il est
// inférieur au premier report de la file (retryDelaySQL).
const projectTimeout = 5 * time.Second

// projectWait est le temps qu'un RPC laisse à ses projections avant de répondre. En temps
// normal elles aboutissent bien avant, et le client lit des classements à jour dès sa
// réponse ; sinon la réponse part sans elles, et elles continuent ou sont rattrapées.
const projectWait = time.Second

// projectRounds borne les écritures d'une application dont l'état change sous elle.
const projectRounds = 4

// errUnstable est rendue quand l'état du joueur a changé à chaque relecture.
var errUnstable = errors.New("état modifié pendant chaque écriture")

// WeekStart rend le début de la semaine de classement qui contient t : lundi à 00:00 UTC
// (annexe A), l'instant où le classement hebdomadaire de Nakama repart de zéro.
func WeekStart(t time.Time) time.Time {
	t = t.UTC()
	day := time.Date(t.Year(), t.Month(), t.Day(), 0, 0, 0, 0, time.UTC)
	return day.AddDate(0, 0, -((int(day.Weekday()) + 6) % 7))
}

// Project applique les projections dues d'un joueur : classement de la semaine,
// classement de la meilleure série, copie du profil dans le stockage Nakama.
//
// Ce sont des projections, pas des incréments : chaque valeur écrite est recalculée à
// partir de SQL au moment d'écrire. Le score de la semaine est la somme des points des
// rencontres « completed » du joueur depuis lundi 00:00 UTC ; la meilleure série est
// player_state.best_streak ; l'objet de profil est une copie de player_state. Un compte
// exclu des classements, ou sans point, n'y a pas de ligne : elle est retirée. Appliquer
// une projection deux fois, ou en retard, donne donc le même résultat.
//
// Aucune transaction ni aucun verrou de la base n'est tenu pendant que Nakama écrit :
//
//  1. les lignes dues sont réclamées (Store.Claim) : leur échéance est repoussée, et
//     c'est validé. Si la suite échoue ou si le serveur s'arrête, elles redeviennent dues
//     plus tard, d'elles-mêmes, sans retenir les autres joueurs ;
//  2. l'état est lu (Store.Snapshot), puis écrit dans Nakama, sous projectTimeout ;
//  3. l'état est relu. S'il vaut ce qui vient d'être écrit, les lignes réclamées sont
//     retirées (Store.Release) ; sinon l'écriture est refaite avec la nouvelle valeur.
//
// La relecture du point 3 remplace le verrou : de deux applications simultanées du même
// joueur, celle qui écrit en dernier relit ensuite l'état ; si elle a écrit une valeur
// dépassée, elle le voit et la corrige. Un règlement validé après cette relecture a noté
// sa propre ligne dans la file, dont l'application écrira après.
//
// Semaine. La somme porte sur la semaine en cours à l'instant de l'écriture : un
// rattrapage qui passe après lundi 00:00 écrit le score de la nouvelle semaine (aucune
// ligne s'il est nul), jamais celui de la précédente. Si la semaine change pendant
// l'écriture, la relecture diffère et l'écriture est refaite.
//
// Compte supprimé. Si le compte du joueur n'existe plus, avant ou après l'écriture, la
// projection est abandonnée et tout ce que le jeu garde du joueur est effacé (Purge).
func (s *Service) Project(ctx context.Context, userID string) error {
	ctx, cancel := context.WithTimeout(ctx, projectTimeout)
	defer cancel()
	if err := s.apply(ctx, userID); err != nil {
		return fmt.Errorf("encounter: projections de %s : %w", userID, err)
	}
	return nil
}

// written est ce qu'une application a écrit en dernier.
type written struct {
	week     time.Time
	snapshot Snapshot
}

func (s *Service) apply(ctx context.Context, userID string) error {
	s.slotsOnce.Do(func() { s.slots = make(chan struct{}, projectors) })
	select {
	case s.slots <- struct{}{}:
		defer func() { <-s.slots }()
	case <-ctx.Done():
		return ctx.Err()
	}
	claim, err := s.Store.Claim(ctx, userID)
	if err != nil {
		return fmt.Errorf("réclamation : %w", err)
	}
	if len(claim.IDs) == 0 {
		return nil
	}
	var last *written
	for range projectRounds + 1 {
		week := WeekStart(s.Now())
		snapshot, err := s.Store.Snapshot(ctx, userID, week)
		if err != nil {
			return fmt.Errorf("lecture : %w", err)
		}
		if !snapshot.AccountExists {
			// Abandon : le nettoyage retire aussi les lignes réclamées.
			_, err := s.Purge(ctx, userID)
			return err
		}
		state := snapshot.State
		// Jamais créé : rien à projeter. Écrit et inchangé : c'est fait.
		if state == nil || (last != nil && last.week.Equal(week) && reflect.DeepEqual(last.snapshot, snapshot)) {
			if err := s.Store.Release(ctx, claim); err != nil {
				return fmt.Errorf("retrait de la file : %w", err)
			}
			return nil
		}
		weekly, bestStreak := snapshot.WeeklyPoints, state.BestStreak
		if state.ExcludedFromLeaderboards {
			weekly, bestStreak = 0, 0
		}
		var errs []error
		if slices.Contains(claim.Kinds, KindProfile) {
			errs = append(errs, s.Mirror.WriteProfile(ctx, state))
		}
		if slices.Contains(claim.Kinds, KindWeekly) {
			errs = append(errs, s.Boards.Write(ctx, leaderboard.Weekly, userID, weekly))
		}
		if slices.Contains(claim.Kinds, KindBestStreak) {
			errs = append(errs, s.Boards.Write(ctx, leaderboard.BestStreak, userID, bestStreak))
		}
		if err := errors.Join(errs...); err != nil {
			// Le compte a pu être supprimé pendant l'écriture : la copie du profil est alors
			// refusée (clé étrangère du stockage) alors qu'une ligne de classement, que
			// rien ne retient, vient d'être réinscrite. Elle part avec le reste.
			if after, readErr := s.Store.Snapshot(ctx, userID, week); readErr == nil && !after.AccountExists {
				_, err := s.Purge(ctx, userID)
				return err
			}
			return err
		}
		last = &written{week: week, snapshot: snapshot}
	}
	return errUnstable
}

// project lance les projections d'un joueur à la fin d'un RPC et les attend au plus
// projectWait. Elles ne suivent ni la connexion du client ni le délai du RPC ; un échec ne
// change pas la réponse : ce qui fait foi est validé, et la file garde la projection pour
// Drain.
func (s *Service) project(ctx context.Context, userID string) {
	done := make(chan struct{})
	go func() {
		defer close(done)
		if err := s.Project(context.WithoutCancel(ctx), userID); err != nil {
			s.Warn("projections en attente, à rattraper : %v", err)
		}
	}()
	timer := time.NewTimer(projectWait)
	defer timer.Stop()
	select {
	case <-done:
	case <-timer.C:
	}
}

// Drain rattrape les projections dues restées dans la file : celles qu'un RPC n'a pas pu
// appliquer (panne de Nakama, arrêt du serveur juste après la validation). À lancer
// régulièrement. Rend le nombre de joueurs traités sans erreur.
//
// Chaque joueur lu est réclamé, donc appliqué, abandonné ou repoussé : il ne revient pas
// dans la lecture suivante de la même passe, qui sert ainsi tous les joueurs dus, même
// derrière des centaines de lignes en échec.
func (s *Service) Drain(ctx context.Context) (int, error) {
	var mu sync.Mutex
	var errs []error
	done := 0
	for range drainRounds {
		users, err := s.Store.PendingUsers(ctx, drainBatch)
		if err != nil {
			return done, errors.Join(append(errs, fmt.Errorf("encounter: file des projections : %w", err))...)
		}
		var workers sync.WaitGroup
		slots := make(chan struct{}, drainWorkers)
		for _, userID := range users {
			slots <- struct{}{}
			workers.Go(func() {
				defer func() { <-slots }()
				err := s.Project(ctx, userID)
				mu.Lock()
				defer mu.Unlock()
				if err != nil {
					errs = append(errs, err)
					return
				}
				done++
			})
		}
		workers.Wait()
		if len(users) < drainBatch || ctx.Err() != nil {
			break
		}
	}
	return done, errors.Join(errs...)
}
