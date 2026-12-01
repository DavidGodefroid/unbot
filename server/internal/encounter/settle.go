package encounter

import (
	"context"
	"encoding/json"
	"errors"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
)

// settleTimeout borne le travail d'un RPC une fois son entrée validée. Ce travail ne
// suit plus la connexion du client (voir detach) : il lui faut son propre délai.
const settleTimeout = 20 * time.Second

// catchUpBatch borne les rencontres d'un joueur dont les écritures dérivées sont
// rattrapées à chaque complétion.
const catchUpBatch = 8

// detach rend un contexte qui garde les valeurs de ctx mais pas son annulation : Nakama
// annule le contexte d'un RPC quand le client coupe la connexion, et une rencontre réglée
// à moitié ferait perdre son crédit au joueur, ou garder sa série à qui abandonne.
func detach(ctx context.Context) (context.Context, context.CancelFunc) {
	return context.WithTimeout(context.WithoutCancel(ctx), settleTimeout)
}

// outcome est le résultat d'une rencontre créditée : la colonne encounters.result, et le
// marqueur d'idempotence gardé dans le profil (profile.Settlement.Result).
type outcome struct {
	Output      Completed `json:"output"`
	Kills       int       `json:"kills"`
	DurationMs  int64     `json:"duration_ms"`
	ShotsFired  int64     `json:"shots_fired"`
	DamageTaken int64     `json:"damage_taken"`
	Died        bool      `json:"died"`
	// BestStreak est le record proposé au classement de la meilleure série.
	BestStreak int64 `json:"best_streak"`
	// Écritures dérivées encore à faire (taskBoards, taskCell) : retirées une à une.
	BoardsPending bool `json:"boards_pending,omitempty"`
	CellPending   bool `json:"cell_pending,omitempty"`
}

// errUnchanged arrête une écriture de profil qui ne changerait rien.
var errUnchanged = errors.New("encounter: profil inchangé")

// forfeit règle dans le profil des rencontres qui ne seront pas créditées (abandonnées,
// expirées, rejetées) : chacune termine la série, comme une mort, sauf si elle y est déjà
// réglée. Avec exclude, le compte est aussi exclu des classements. Tout tient dans une
// seule écriture versionnée. credited rend le résultat des rencontres que le profil avait
// déjà créditées : un crédit a croisé l'abandon, et c'est lui qui vaut.
func (s *Service) forfeit(ctx context.Context, userID string, encounterIDs []string, exclude bool) (credited map[string][]byte, err error) {
	var stored profile.Stored
	var excluded bool
	_, err = s.Profiles.Update(ctx, userID, func(p *profile.Stored) error {
		credited, excluded = map[string][]byte{}, false
		ended := false
		for _, id := range encounterIDs {
			settlement, settled := p.Settlement(id)
			switch {
			case !settled:
				p.Settle(id, nil)
				ended = true
			case len(settlement.Result) > 0:
				credited[id] = settlement.Result
			}
		}
		if ended {
			p.EndStreak()
		}
		if exclude && !p.ExcludedFromLeaderboards {
			p.ExcludedFromLeaderboards, p.LeaderboardRemovalPending, excluded = true, true, true
		}
		stored = *p
		if !ended && !excluded {
			return errUnchanged
		}
		return nil
	})
	if err != nil && !errors.Is(err, errUnchanged) {
		return nil, err
	}
	if excluded {
		limits := s.Balance.Progression.Plausibility
		s.Warn("compte %s exclu des classements : %d contrôles de vraisemblance échoués en %d h", userID, limits.FailuresBeforeExclusion, limits.FailureWindowHours)
	}
	if stored.ExcludedFromLeaderboards && stored.LeaderboardRemovalPending {
		s.removeFromBoards(ctx, userID, true)
	}
	return credited, nil
}

// abandon règle une rencontre échue : le profil d'abord, la table ensuite. Rend vrai si
// elle est passée à « expired ».
func (s *Service) abandon(ctx context.Context, ref Ref) bool {
	credited, err := s.forfeit(ctx, ref.UserID, []string{ref.ID}, false)
	if err != nil {
		s.Warn("rencontre échue %s non réglée : %v", ref.ID, err)
		return false
	}
	status := StatusExpired
	if credited[ref.ID] != nil {
		status = StatusCompleted
	}
	closed, err := s.Store.Close(ctx, ref.ID, status, credited[ref.ID])
	if err != nil {
		s.Warn("rencontre échue %s non fermée : %v", ref.ID, err)
	}
	return closed && status == StatusExpired
}

// removeFromBoards retire un compte exclu des classements. pending dit si le profil note
// déjà le retrait comme restant à faire : la note est levée quand il aboutit, posée quand
// il échoue, pour qu'il soit retenté à la complétion suivante et par la tâche de rétention.
func (s *Service) removeFromBoards(ctx context.Context, userID string, pending bool) {
	removeErr := s.Boards.Remove(ctx, userID)
	if removeErr != nil {
		s.Warn("compte %s exclu, mais ses lignes de classement n'ont pas pu être retirées : %v", userID, removeErr)
	}
	if (removeErr != nil) == pending {
		return
	}
	if _, err := s.Profiles.Update(ctx, userID, func(p *profile.Stored) error {
		p.LeaderboardRemovalPending = removeErr != nil
		return nil
	}); err != nil {
		s.Warn("retrait des classements de %s : état non noté dans le profil : %v", userID, err)
	}
}

// catchUp fait les écritures dérivées de la rencontre qui vient d'être fermée, puis celles
// que le joueur a encore en attente, et retente le retrait des classements d'un exclu.
func (s *Service) catchUp(ctx context.Context, stored *profile.Stored, closed Derived) {
	s.derive(ctx, closed, stored.ExcludedFromLeaderboards)
	pending, err := s.Store.Pending(ctx, closed.UserID, catchUpBatch)
	if err != nil {
		s.Warn("écritures dérivées de %s non lues : %v", closed.UserID, err)
	}
	for _, derived := range pending {
		if derived.ID != closed.ID { // un échec à l'instant n'est pas retenté dans la foulée
			s.derive(ctx, derived, stored.ExcludedFromLeaderboards)
		}
	}
	if stored.ExcludedFromLeaderboards && stored.LeaderboardRemovalPending {
		s.removeFromBoards(ctx, closed.UserID, true)
	}
}

// derive fait les écritures dérivées d'une rencontre terminée : classements, kills de la
// cellule. Chacune est d'abord réclamée dans la table (Store.Claim), ce qui la réserve à
// un seul appel, puis écrite ; en cas d'échec la marque est remise et l'écriture sera
// retentée. Une écriture n'est donc jamais faite deux fois ; un arrêt du serveur entre la
// réclamation et l'écriture la fait perdre (les points d'une rencontre au classement de
// la semaine), sans toucher à l'expérience ni à la série, qui sont dans le profil.
func (s *Service) derive(ctx context.Context, derived Derived, excluded bool) {
	var result outcome
	if err := json.Unmarshal(derived.Result, &result); err != nil {
		s.Warn("résultat de la rencontre %s illisible : %v", derived.ID, err)
		return
	}
	if result.BoardsPending {
		s.claimed(ctx, derived.ID, taskBoards, func() error {
			return s.submit(ctx, derived.UserID, result.Output.Points, result.BestStreak, excluded)
		})
	}
	if result.CellPending {
		s.claimed(ctx, derived.ID, taskCell, func() error {
			if derived.Cell == "" { // effacée après 24 h : les kills ne sont plus attribuables
				return nil
			}
			killedAt := derived.IssuedAt.Add(time.Duration(result.DurationMs) * time.Millisecond)
			return s.Cells.RecordKills(ctx, derived.Cell, result.Kills, killedAt)
		})
	}
}

func (s *Service) claimed(ctx context.Context, id, task string, write func() error) {
	claimed, err := s.Store.Claim(ctx, id, task)
	if err != nil {
		s.Warn("rencontre %s : %s non réclamée : %v", id, task, err)
	}
	if !claimed {
		return
	}
	if err := write(); err != nil {
		s.Warn("rencontre %s : %s en échec, à retenter : %v", id, task, err)
		if err := s.Store.Restore(ctx, id, task); err != nil {
			s.Warn("rencontre %s : %s perdue, marque non remise : %v", id, task, err)
		}
	}
}

// submit écrit les classements d'un joueur qui n'en est pas exclu. L'exclusion est
// revérifiée après l'écriture : si le compte a été exclu entre-temps, le retrait de ses
// lignes a pu passer avant elle, et il est refait. Une soumission concurrente ne peut
// donc pas réinscrire un exclu.
func (s *Service) submit(ctx context.Context, userID string, weeklyPoints, bestStreak int64, excluded bool) error {
	if excluded {
		return nil
	}
	if err := s.Boards.Submit(ctx, userID, weeklyPoints, bestStreak); err != nil {
		return err
	}
	after, err := s.Profiles.Load(ctx, userID)
	if err != nil {
		s.Warn("classements de %s écrits, exclusion non revérifiée : %v", userID, err)
		return nil
	}
	if after.ExcludedFromLeaderboards {
		s.removeFromBoards(ctx, userID, after.LeaderboardRemovalPending)
	}
	return nil
}
