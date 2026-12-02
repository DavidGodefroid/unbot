package module

import (
	"context"
	"fmt"
	"slices"

	"github.com/heroiclabs/nakama-common/api"

	"github.com/davidgodefroid/unbot/server/internal/leaderboard"
)

// Classements Nakama du jeu (docs/spec.md, annexe A). Tous deux sont « authoritative » :
// seul le module y écrit, aucun client ne peut soumettre de score.
//
//   - weeklyBoard : somme des points de la semaine, remise à zéro par l'expression cron de
//     balance/progression.json (« 0 0 * * 1 » : lundi à 00:00 UTC ; Nakama évalue les
//     expressions en UTC) ;
//   - bestStreakBoard : plus haut score atteint en une série, sans remise à zéro.
//
// Les deux sont des projections de SQL (encounter.Service.Project) : le module y écrit
// toujours la valeur courante entière, avec l'opérateur « set » (le score écrit remplace
// le précédent), jamais un incrément. Écrire deux fois la même valeur ne change rien.
//
// Ordre décroissant, rangs activés. Nakama ne modifie pas un classement qui existe déjà :
// l'opérateur est donc aussi imposé à chaque écriture (boards.Write).
const (
	weeklyBoard     = "weekly"
	bestStreakBoard = "best_streak"

	boardSortOrder = "desc"
	boardOperator  = "set"
	// errInvalidCursorText est le texte de l'erreur que Nakama 3.42.0 rend pour un curseur
	// qu'il ne reconnaît pas (server/core_leaderboard.go, ErrLeaderboardInvalidCursor) ;
	// nakama-common n'exporte pas cette erreur.
	errInvalidCursorText = "leaderboard cursor invalid"
)

var boardIDs = map[string]string{leaderboard.Weekly: weeklyBoard, leaderboard.BestStreak: bestStreakBoard}

// createLeaderboards crée les deux classements s'ils n'existent pas.
func createLeaderboards(ctx context.Context, nk Nakama, weeklyResetCron string) error {
	if err := nk.LeaderboardCreate(ctx, weeklyBoard, true, boardSortOrder, boardOperator, weeklyResetCron, nil, true); err != nil {
		return fmt.Errorf("classement %s (remise à zéro %q) : %w", weeklyBoard, weeklyResetCron, err)
	}
	if err := nk.LeaderboardCreate(ctx, bestStreakBoard, true, boardSortOrder, boardOperator, "", nil, true); err != nil {
		return fmt.Errorf("classement %s : %w", bestStreakBoard, err)
	}
	return nil
}

// boards écrit et lit les classements Nakama.
type boards struct{ nk Nakama }

// Write implémente encounter.Boards : le score remplace celui de la ligne du joueur pour
// la période en cours du classement (opérateur « set », imposé ici quel que soit celui du
// classement). Un score nul retire la ligne : un joueur sans point, ou exclu, n'est pas
// classé. Les deux opérations visent la ligne de la période en cours, que Nakama calcule
// à l'instant de l'appel.
func (b boards) Write(ctx context.Context, kind, userID string, score int64) error {
	id, found := boardIDs[kind]
	if !found {
		return fmt.Errorf("classement inconnu : %q", kind)
	}
	if score <= 0 {
		return b.nk.LeaderboardRecordDelete(ctx, id, userID)
	}
	set := int(api.Operator_SET)
	_, err := b.nk.LeaderboardRecordWrite(ctx, id, userID, "", score, 0, nil, &set)
	return err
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
