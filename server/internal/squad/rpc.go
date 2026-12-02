package squad

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"sync"

	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/cell"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// ModuleName est le nom sous lequel le match d'escouade est enregistré dans Nakama.
const ModuleName = "unbot_squad"

// Matches est la partie de runtime.NakamaModule qui crée et interroge les matchs.
type Matches interface {
	MatchCreate(ctx context.Context, module string, params map[string]any) (string, error)
	MatchSignal(ctx context.Context, id string, data string) (string, error)
}

// Service porte rpc_create_squad et rpc_join_squad (docs/rpc.md).
type Service struct {
	Matches Matches
	// Resolution est la résolution H3 attendue pour une cellule (spawn.json).
	Resolution int

	mu sync.Mutex
	// created retient le dernier match créé par chaque joueur. Ce n'est qu'un raccourci :
	// le match lui-même dit si le joueur en est encore membre.
	created map[string]string
}

// Created est la sortie de rpc_create_squad, sans « api_version ».
type Created struct {
	MatchID            string `json:"match_id"`
	JoinToken          string `json:"join_token"`
	JoinTokenExpiresAt string `json:"join_token_expires_at"`
}

// Joined est la sortie de rpc_join_squad, sans « api_version ».
type Joined struct {
	MatchID string `json:"match_id"`
}

// HandleCreateSquad crée un match d'escouade dont l'appelant est l'hôte, et rend un jeton
// d'entrée de 2 minutes. Rappelé par un membre d'un match encore ouvert qu'il a créé, il
// rend un nouveau jeton du même match (la cellule de ce nouvel appel est alors ignorée).
func (s *Service) HandleCreateSquad(ctx context.Context, userID string, payload []byte) (any, error) {
	var input struct {
		Cell string `json:"cell"`
	}
	if err := rpc.Decode(payload, &input); err != nil {
		return nil, err
	}
	if input.Cell != "" {
		if err := cell.Validate(input.Cell, s.Resolution); err != nil {
			return nil, err
		}
	}
	s.mu.Lock()
	matchID := s.created[userID]
	s.mu.Unlock()
	if matchID != "" {
		reply, err := s.signal(ctx, matchID, signal{Op: "token", UserID: userID})
		if err == nil && reply.Error == "" {
			return Created{MatchID: matchID, JoinToken: reply.Token, JoinTokenExpiresAt: reply.ExpiresAt}, nil
		}
		if err != nil && !notFound(err) {
			return nil, err
		}
	}
	matchID, err := s.Matches.MatchCreate(ctx, ModuleName, map[string]any{"creator": userID, "cell": input.Cell})
	if err != nil {
		return nil, fmt.Errorf("squad: création du match : %w", err)
	}
	s.mu.Lock()
	if s.created == nil {
		s.created = map[string]string{}
	}
	s.created[userID] = matchID
	s.mu.Unlock()
	reply, err := s.signal(ctx, matchID, signal{Op: "token", UserID: userID})
	if err != nil || reply.Error != "" {
		return nil, fmt.Errorf("squad: jeton du match créé : %w (%s)", err, reply.Error)
	}
	return Created{MatchID: matchID, JoinToken: reply.Token, JoinTokenExpiresAt: reply.ExpiresAt}, nil
}

// HandleJoinSquad réserve une place dans le match d'un jeton d'entrée. Le client rejoint
// ensuite le match par le socket Nakama.
func (s *Service) HandleJoinSquad(ctx context.Context, userID string, payload []byte) (any, error) {
	var input struct {
		JoinToken string `json:"join_token"`
	}
	if err := rpc.Decode(payload, &input); err != nil {
		return nil, err
	}
	if input.JoinToken == "" {
		return nil, rpc.Errorf(rpc.InvalidArgument, "join_token est absent")
	}
	matchID := MatchIDOfToken(input.JoinToken)
	if matchID == "" {
		return nil, rpc.Errorf(rpc.NotFound, "jeton inconnu")
	}
	reply, err := s.signal(ctx, matchID, signal{Op: "join", UserID: userID, Token: input.JoinToken})
	switch {
	case notFound(err):
		return nil, rpc.Errorf(rpc.NotFound, "escouade fermée")
	case err != nil:
		return nil, err
	case reply.Error == "":
		return Joined{MatchID: matchID}, nil
	case reply.Error == string(rpc.NotFound), reply.Error == string(rpc.Expired), reply.Error == string(rpc.SquadFull):
		return nil, rpc.Errorf(rpc.Code(reply.Error), "entrée refusée par l'escouade")
	}
	return nil, fmt.Errorf("squad: réponse inattendue du match : %s", reply.Error)
}

func (s *Service) signal(ctx context.Context, matchID string, in signal) (SignalReply, error) {
	data, _ := json.Marshal(in)
	out, err := s.Matches.MatchSignal(ctx, matchID, string(data))
	if err != nil {
		return SignalReply{}, err
	}
	var reply SignalReply
	if err := json.Unmarshal([]byte(out), &reply); err != nil {
		return SignalReply{}, fmt.Errorf("squad: réponse du match illisible : %w", err)
	}
	return reply, nil
}

// notFound dit si le match n'existe pas (ou plus) d'après Nakama.
func notFound(err error) bool {
	return errors.Is(err, runtime.ErrMatchNotFound) || errors.Is(err, runtime.ErrMatchIdInvalid)
}
