package encounter

import (
	"context"
	"errors"
	"fmt"
	"maps"
	"reflect"
	"slices"
	"sync"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/leaderboard"
)

// projectors borne les applications de projections en cours à la fois : chacune fait
// écrire Nakama, qui prend ses propres connexions à la base.
const projectors = 8

// Rattrapage (Drain). drainWorkers joueurs sont servis à la fois. Un travailleur ne sert
// que les joueurs jamais tentés, les plus anciens d'abord ; les autres servent les
// jamais tentés les plus récents d'abord, puis les joueurs déjà en échec, au plus
// failedWorkers à la fois : chaque bout de la file des jamais tentés garde un travailleur
// libre. Un travailleur qui n'a rien le droit de prendre relit la file toutes les
// drainPoll tant qu'une application est en cours.
const (
	drainWorkers  = 4
	failedWorkers = drainWorkers - 2
	drainPoll     = 200 * time.Millisecond
	// drainRetakes borne les applications d'un même joueur dans une passe : il revient
	// s'il a de nouvelles projections dues, pas indéfiniment.
	drainRetakes = 3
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
// appliquer (panne de Nakama, arrêt du serveur juste après la validation, places de
// projection toutes prises). À lancer régulièrement. Rend le nombre d'applications faites
// sans erreur.
//
// Un échec rapide (compte supprimé) ne retarde personne. Un échec lent (ligne de stockage
// verrouillée : chaque essai attend projectTimeout) occupe un travailleur ; tant qu'un
// joueur n'a pas été tenté, rien ne le distingue d'un joueur dont la projection va
// réussir. D'où :
//
//   - la file est relue avant chaque prise (Store.PendingUsers) : un joueur noté pendant
//     la passe est servi à la prise suivante, pas à la passe suivante ;
//   - un joueur pris est réclamé (Store.Claim) avant d'être écrit : il est dès lors
//     « tenté » (Pending.Failed) et repoussé ; une passe coupée par son délai ne le
//     remet pas en tête, un joueur en échec n'est plus repris dans la même passe ;
//   - les joueurs jamais tentés passent avant ceux en échec, par les deux bouts : un
//     travailleur prend les plus anciens, les autres les plus récents. Des lignes en
//     échec lent notées AVANT un joueur ne retiennent que le premier ; notées APRÈS lui,
//     en rafale, que les autres ;
//   - au plus failedWorkers joueurs déjà en échec sont servis à la fois.
//
// Limite : un joueur noté entre deux rafales d'échecs lents jamais tentés attend que l'un
// des deux bouts arrive à lui, à raison d'un joueur par projectTimeout et par
// travailleur.
func (s *Service) Drain(ctx context.Context) (int, error) {
	var (
		mu         sync.Mutex
		errs       []error
		done       int
		skip       = map[string]bool{} // en cours, ou en échec dans cette passe
		inFlight   int
		failedBusy int
		stopped    bool
		applied    = map[string]int{}
	)
	// take choisit le joueur suivant, sous mu. wait : rien à prendre pour l'instant, mais
	// une application en cours peut encore en libérer le droit.
	take := func(oldest bool) (next Pending, ok, wait bool) {
		if stopped || ctx.Err() != nil {
			return Pending{}, false, false
		}
		pending, err := s.Store.PendingUsers(ctx, 1, slices.Collect(maps.Keys(skip)), oldest)
		if err != nil {
			stopped = true
			errs = append(errs, fmt.Errorf("encounter: file des projections : %w", err))
			return Pending{}, false, false
		}
		// Les joueurs qui n'ont jamais échoué sont en tête : si le premier a déjà échoué,
		// il n'y en a pas d'autre.
		if len(pending) == 0 || (pending[0].Failed && failedBusy >= failedWorkers) {
			return Pending{}, false, inFlight > 0
		}
		return pending[0], true, false
	}
	worker := func(oldest bool) {
		timer := time.NewTimer(0)
		defer timer.Stop()
		for {
			mu.Lock()
			next, ok, wait := take(oldest)
			if ok {
				skip[next.UserID] = true
				inFlight++
				if next.Failed {
					failedBusy++
				}
			}
			mu.Unlock()
			if !ok {
				if !wait {
					return
				}
				timer.Reset(drainPoll)
				select {
				case <-ctx.Done():
					return
				case <-timer.C:
				}
				continue
			}
			err := s.Project(ctx, next.UserID)
			mu.Lock()
			inFlight--
			if next.Failed {
				failedBusy--
			}
			if err != nil {
				errs = append(errs, err)
			} else {
				// Appliqué : il ne revient que si une nouvelle projection est notée.
				done++
				if applied[next.UserID]++; applied[next.UserID] < drainRetakes {
					delete(skip, next.UserID)
				}
			}
			mu.Unlock()
		}
	}
	var workers sync.WaitGroup
	for i := range drainWorkers {
		workers.Go(func() { worker(i == 0) })
	}
	workers.Wait()
	return done, errors.Join(errs...)
}
