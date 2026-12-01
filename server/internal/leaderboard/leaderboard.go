// Package leaderboard porte le RPC rpc_get_leaderboard (docs/rpc.md) : classement
// hebdomadaire et classement de la meilleure série (docs/spec.md, annexe A). Les
// classements eux-mêmes sont ceux de Nakama ; ce paquet ne les connaît que par Board.
package leaderboard

import (
	"context"
	"errors"
	"fmt"

	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// Types de classement de docs/rpc.md.
const (
	Weekly     = "WEEKLY"      // somme des points de la semaine, remise à zéro le lundi à 00:00 UTC
	BestStreak = "BEST_STREAK" // plus haut score atteint en une seule série, sans remise à zéro
)

// PageSize est la taille d'une page, fixée par le contrat : 50 entrées au plus.
const PageSize = 50

// ErrInvalidCursor est rendue par Board.Page pour un curseur qu'il n'a pas émis, émis
// pour un autre classement, ou périmé par la remise à zéro de la semaine.
var ErrInvalidCursor = errors.New("leaderboard: curseur invalide")

// Entry est une ligne de classement.
type Entry struct {
	Rank        int64  `json:"rank"`
	UserID      string `json:"user_id"`
	DisplayName string `json:"display_name"`
	Score       int64  `json:"score"`
}

// Board lit un classement.
type Board interface {
	// Page rend au plus limit entrées du classement kind à partir de cursor (vide : la
	// première page), la ligne du joueur userID (nil s'il n'est pas classé) et le curseur
	// de la page suivante, vide à la dernière.
	Page(ctx context.Context, kind, cursor, userID string, limit int) (entries []Entry, own *Entry, next string, err error)
}

// Service répond à rpc_get_leaderboard.
type Service struct {
	Board Board
}

// Page est la sortie de rpc_get_leaderboard, sans « api_version ». Own est absent si le
// joueur n'est pas classé.
type Page struct {
	Kind       string  `json:"kind"`
	Entries    []Entry `json:"entries"`
	Own        *Entry  `json:"own,omitempty"`
	NextCursor string  `json:"next_cursor"`
}

// HandleGetLeaderboard est le handler de rpc_get_leaderboard.
func (s *Service) HandleGetLeaderboard(ctx context.Context, userID string, payload []byte) (any, error) {
	var input struct {
		Kind   string `json:"kind"`
		Cursor string `json:"cursor"`
	}
	if err := rpc.Decode(payload, &input); err != nil {
		return nil, err
	}
	if input.Kind != Weekly && input.Kind != BestStreak {
		return nil, rpc.Errorf(rpc.InvalidArgument, "kind doit valoir %s ou %s", Weekly, BestStreak)
	}
	entries, own, next, err := s.Board.Page(ctx, input.Kind, input.Cursor, userID, PageSize)
	if errors.Is(err, ErrInvalidCursor) {
		return nil, rpc.Errorf(rpc.InvalidArgument, "cursor n'est pas un curseur valide de ce classement")
	}
	if err != nil {
		return nil, fmt.Errorf("leaderboard: lecture : %w", err)
	}
	if entries == nil {
		entries = []Entry{}
	}
	return Page{Kind: input.Kind, Entries: entries, Own: own, NextCursor: next}, nil
}
