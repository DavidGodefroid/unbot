package encounter

import (
	"context"
	"errors"
	"fmt"

	"github.com/davidgodefroid/unbot/server/internal/leaderboard"
)

// orphanBatch borne les joueurs sans compte qu'une passe de nettoyage traite.
const orphanBatch = 500

// Purge efface tout ce que le jeu garde d'un joueur dont le compte est supprimé
// (docs/spec.md, section 7 ; docs/rpc.md, « Suppression du compte ») : son état, ses
// rencontres, ses signalements et ses projections en attente, en une transaction, puis
// ses lignes de classement. Rien ne survit ; seuls restent les kills déjà comptés dans
// cell_state, agrégat anonyme. Rend le nombre de lignes SQL effacées.
//
// Nakama efface lui-même, avec le compte, ses objets de stockage et ses lignes de
// classement. Les classements sont repris ici pour le cas où une projection en vol en
// aurait réinscrit une après la suppression ; l'objet de profil, lui, ne peut pas être
// réécrit sans compte (clé étrangère du stockage).
//
// Appelée après la suppression du compte par le client, par une projection qui trouve le
// compte disparu, et par PurgeOrphans. La refaire ne change rien.
func (s *Service) Purge(ctx context.Context, userID string) (int64, error) {
	rows, err := s.Store.PurgePlayer(ctx, userID)
	if err != nil {
		return 0, fmt.Errorf("encounter: effacement du joueur %s : %w", userID, err)
	}
	err = errors.Join(s.Boards.Write(ctx, leaderboard.Weekly, userID, 0), s.Boards.Write(ctx, leaderboard.BestStreak, userID, 0))
	if err != nil {
		return rows, fmt.Errorf("encounter: classements du joueur %s : %w", userID, err)
	}
	return rows, nil
}

// PurgeOrphans efface les données des joueurs qui n'ont plus de compte : ceux qu'une
// suppression faite hors de l'API client (console de Nakama, API serveur) n'a pas
// signalée au module, et ce qu'un appel encore en vol aurait écrit juste après une
// suppression. À lancer régulièrement. Rend le nombre de joueurs nettoyés.
func (s *Service) PurgeOrphans(ctx context.Context) (int, error) {
	users, err := s.Store.Orphans(ctx, orphanBatch)
	if err != nil {
		return 0, fmt.Errorf("encounter: recherche des joueurs sans compte : %w", err)
	}
	var errs []error
	purged := 0
	for _, userID := range users {
		if _, err := s.Purge(ctx, userID); err != nil {
			errs = append(errs, err)
			continue
		}
		purged++
	}
	return purged, errors.Join(errs...)
}
