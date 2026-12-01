package module

import (
	"context"
	"errors"
	"fmt"
	"slices"

	"github.com/heroiclabs/nakama-common/api"

	"github.com/davidgodefroid/unbot/server/internal/leaderboard"
)

// Classements Nakama du jeu (docs/spec.md, annexe A). Tous deux sont « authoritative » :
// seul le module y écrit, aucun client ne peut soumettre de score.
//
//   - weeklyBoard : somme des points de la semaine. Opérateur « incr » (chaque écriture
//     s'ajoute au score), remise à zéro par l'expression cron de balance/progression.json
//     (« 0 0 * * 1 » : lundi à 00:00 UTC ; Nakama évalue les expressions en UTC).
//   - bestStreakBoard : plus haut score atteint en une série. Opérateur « best » (seul un
//     score supérieur remplace le précédent), sans remise à zéro.
//
// Ordre décroissant, rangs activés. Nakama ne modifie pas un classement qui existe déjà :
// changer l'expression cron dans balance/ ne touche pas un classement déjà créé.
const (
	weeklyBoard     = "weekly"
	bestStreakBoard = "best_streak"

	boardSortOrder = "desc"
	// errInvalidCursorText est le texte de l'erreur que Nakama 3.42.0 rend pour un curseur
	// qu'il ne reconnaît pas (server/core_leaderboard.go, ErrLeaderboardInvalidCursor) ;
	// nakama-common n'exporte pas cette erreur.
	errInvalidCursorText = "leaderboard cursor invalid"
)

var boardIDs = map[string]string{leaderboard.Weekly: weeklyBoard, leaderboard.BestStreak: bestStreakBoard}

// createLeaderboards crée les deux classements s'ils n'existent pas.
func createLeaderboards(ctx context.Context, nk Nakama, weeklyResetCron string) error {
	if err := nk.LeaderboardCreate(ctx, weeklyBoard, true, boardSortOrder, "incr", weeklyResetCron, nil, true); err != nil {
		return fmt.Errorf("classement %s (remise à zéro %q) : %w", weeklyBoard, weeklyResetCron, err)
	}
	if err := nk.LeaderboardCreate(ctx, bestStreakBoard, true, boardSortOrder, "best", "", nil, true); err != nil {
		return fmt.Errorf("classement %s : %w", bestStreakBoard, err)
	}
	return nil
}

// boards écrit et lit les classements Nakama.
type boards struct{ nk Nakama }

// Submit implémente encounter.Boards. Un score nul n'est pas écrit : un joueur qui n'a
// marqué aucun point n'est pas classé.
func (b boards) Submit(ctx context.Context, userID string, weeklyPoints, bestStreak int64) error {
	var errs []error
	if weeklyPoints > 0 {
		_, err := b.nk.LeaderboardRecordWrite(ctx, weeklyBoard, userID, "", weeklyPoints, 0, nil, nil)
		errs = append(errs, err)
	}
	if bestStreak > 0 {
		_, err := b.nk.LeaderboardRecordWrite(ctx, bestStreakBoard, userID, "", bestStreak, 0, nil, nil)
		errs = append(errs, err)
	}
	return errors.Join(errs...)
}

// Remove implémente encounter.Boards.
func (b boards) Remove(ctx context.Context, userID string) error {
	return errors.Join(
		b.nk.LeaderboardRecordDelete(ctx, weeklyBoard, userID),
		b.nk.LeaderboardRecordDelete(ctx, bestStreakBoard, userID),
	)
}

// Page implémente leaderboard.Board. Les pseudonymes sont lus dans les comptes au moment
// de la lecture : tant qu'un joueur n'en a pas choisi, c'est son nom d'utilisateur.
func (b boards) Page(ctx context.Context, kind, cursor, userID string, limit int) ([]leaderboard.Entry, *leaderboard.Entry, string, error) {
	records, owner, next, _, err := b.nk.LeaderboardRecordsList(ctx, boardIDs[kind], []string{userID}, limit, cursor, 0)
	if err != nil {
		if err.Error() == errInvalidCursorText {
			err = leaderboard.ErrInvalidCursor
		}
		return nil, nil, "", err
	}
	ids := make([]string, 0, len(records)+len(owner))
	for _, record := range slices.Concat(records, owner) {
		ids = append(ids, record.GetOwnerId())
	}
	users, err := b.nk.UsersGetId(ctx, ids, nil)
	if err != nil {
		return nil, nil, "", fmt.Errorf("pseudonymes : %w", err)
	}
	names := make(map[string]string, len(users))
	for _, user := range users {
		names[user.GetId()] = user.GetDisplayName()
		if names[user.GetId()] == "" {
			names[user.GetId()] = user.GetUsername()
		}
	}
	entry := func(record *api.LeaderboardRecord) leaderboard.Entry {
		return leaderboard.Entry{Rank: record.GetRank(), UserID: record.GetOwnerId(), DisplayName: names[record.GetOwnerId()], Score: record.GetScore()}
	}
	entries := make([]leaderboard.Entry, 0, len(records))
	for _, record := range records {
		entries = append(entries, entry(record))
	}
	var own *leaderboard.Entry
	if len(owner) > 0 {
		e := entry(owner[0])
		own = &e
	}
	return entries, own, next, nil
}
