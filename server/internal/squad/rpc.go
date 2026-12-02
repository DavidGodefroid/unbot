package squad

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"sync"
	"time"

	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/cell"
	"github.com/davidgodefroid/unbot/server/internal/profile"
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
	// LoadState lit l'état qui fait foi d'un joueur (player_state), avant son entrée dans
	// un match : jamais dans la boucle du match.
	LoadState func(ctx context.Context, userID string) (*profile.State, error)
	// Now rend l'heure (time.Now si nil) : oubli des jetons échus.
	Now func() time.Time
	// Accounts donne le pseudonyme filtré du compte (ADR 0013), annoncé aux membres dans
	// SquadRoster (ADR 0015). Nil ou en erreur : pseudonyme vide, l'entrée n'est pas refusée.
	Accounts profile.Accounts

	mu sync.Mutex
	// seats retient le match où chaque joueur a une place (ADR 0008, point 8). Le match
	// l'efface quand la place se libère (Forget) ; le match lui-même fait foi.
	seats map[string]string
	// routes mène chaque jeton d'entrée à son match : le jeton ne porte plus l'identifiant
	// du match (ADR 0011, 43 caractères au plus). Le match juge seul validité et usage.
	routes map[string]route
}

// route est le match d'un jeton, oublié une heure après son échéance (expiredTokenMemory).
type route struct {
	matchID string
	expires time.Time
}

// route note le match d'un jeton et oublie les jetons échus depuis plus d'une heure.
func (s *Service) route(token, matchID, expiresAt string, now time.Time) {
	expires, _ := time.Parse(time.RFC3339, expiresAt)
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.routes == nil {
		s.routes = map[string]route{}
	}
	for old, r := range s.routes {
		if now.Sub(r.expires) > expiredTokenMemory {
			delete(s.routes, old)
		}
	}
	s.routes[token] = route{matchID: matchID, expires: expires}
}

func (s *Service) matchOfToken(token string) string {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.routes[token].matchID
}

// Forget oublie la place de userID dans matchID : appelé par le match qui la libère.
func (s *Service) Forget(matchID, userID string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.seats[userID] == matchID {
		delete(s.seats, userID)
	}
}

func (s *Service) remember(matchID, userID string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.seats == nil {
		s.seats = map[string]string{}
	}
	s.seats[userID] = matchID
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
// d'entrée de 2 minutes. Rappelé par tout membre d'un match encore ouvert, l'hôte courant
// compris, il rend un nouveau jeton de ce match (ADR 0008, point 8 ; la cellule de ce
// nouvel appel est alors ignorée).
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
	matchID := s.seats[userID]
	s.mu.Unlock()
	if matchID != "" {
		reply, err := s.signal(ctx, matchID, signal{Op: "token", UserID: userID})
		if err == nil && reply.Error == "" {
			s.route(reply.Token, matchID, reply.ExpiresAt, s.now())
			return Created{MatchID: matchID, JoinToken: reply.Token, JoinTokenExpiresAt: reply.ExpiresAt}, nil
		}
		if err != nil && !notFound(err) {
			return nil, err
		}
		s.Forget(matchID, userID) // match fermé ou place perdue
	}
	state, err := s.LoadState(ctx, userID)
	if err != nil {
		return nil, fmt.Errorf("squad: état du joueur : %w", err) // pas d'entrée avec un état vierge
	}
	encoded, _ := json.Marshal(state)
	matchID, err = s.Matches.MatchCreate(ctx, ModuleName, map[string]any{"creator": userID, "cell": input.Cell, "state": string(encoded), "name": s.displayName(ctx, userID)})
	if err != nil {
		return nil, fmt.Errorf("squad: création du match : %w", err)
	}
	s.remember(matchID, userID)
	reply, err := s.signal(ctx, matchID, signal{Op: "token", UserID: userID})
	if err != nil || reply.Error != "" {
		return nil, fmt.Errorf("squad: jeton du match créé : %w (%s)", err, reply.Error)
	}
	s.route(reply.Token, matchID, reply.ExpiresAt, s.now())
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
	matchID := s.matchOfToken(input.JoinToken)
	if matchID == "" {
		return nil, rpc.Errorf(rpc.NotFound, "jeton inconnu")
	}
	state, err := s.LoadState(ctx, userID)
	if err != nil {
		return nil, fmt.Errorf("squad: état du joueur : %w", err) // pas d'entrée avec un état vierge
	}
	reply, err := s.signal(ctx, matchID, signal{Op: "join", UserID: userID, Token: input.JoinToken, State: state, Name: s.displayName(ctx, userID)})
	switch {
	case notFound(err):
		return nil, rpc.Errorf(rpc.NotFound, "escouade fermée")
	case err != nil:
		return nil, err
	case reply.Error == "":
		s.remember(matchID, userID)
		return Joined{MatchID: matchID}, nil
	case reply.Error == string(rpc.NotFound), reply.Error == string(rpc.Expired), reply.Error == string(rpc.SquadFull):
		return nil, rpc.Errorf(rpc.Code(reply.Error), "entrée refusée par l'escouade")
	}
	return nil, fmt.Errorf("squad: réponse inattendue du match : %s", reply.Error)
}

// displayName rend le pseudonyme du compte, vide s'il est illisible : un nom manquant ne
// coûte pas sa place au joueur.
func (s *Service) displayName(ctx context.Context, userID string) string {
	if s.Accounts == nil {
		return ""
	}
	name, err := s.Accounts.DisplayName(ctx, userID)
	if err != nil {
		return ""
	}
	return name
}

func (s *Service) now() time.Time {
	if s.Now != nil {
		return s.Now()
	}
	return time.Now()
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
