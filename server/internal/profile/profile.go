// Package profile porte le profil du joueur (docs/spec.md, section 6) et le RPC
// rpc_get_profile (docs/rpc.md). Il ne dépend de Nakama que par les interfaces Store
// et Accounts.
package profile

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"

	"github.com/davidgodefroid/unbot/server/internal/progression"
)

// ErrExists est rendue par Store.Create quand le joueur a déjà un profil.
var ErrExists = errors.New("profile: le profil existe déjà")

// Store range un objet JSON par joueur, illisible par les clients.
type Store interface {
	// Read rend l'objet du joueur ; found est faux s'il n'en a pas.
	Read(ctx context.Context, userID string) (value string, found bool, err error)
	// Create écrit l'objet seulement si le joueur n'en a pas, sinon rend ErrExists.
	Create(ctx context.Context, userID, value string) error
}

// Accounts donne le pseudonyme d'un compte.
type Accounts interface {
	DisplayName(ctx context.Context, userID string) (string, error)
}

// Stored est l'objet de stockage du profil. XP fait foi : le niveau et les armes
// renvoyés au client sont toujours recalculés à partir de lui.
type Stored struct {
	XP                       int64           `json:"xp"`
	Level                    int             `json:"level"`
	UnlockedWeapons          []string        `json:"unlocked_weapons"`
	BestStreak               int64           `json:"best_streak"`
	TotalKills               int64           `json:"total_kills"`
	Settings                 json.RawMessage `json:"settings"`
	ExcludedFromLeaderboards bool            `json:"excluded_from_leaderboards"`
}

// View est la sortie de rpc_get_profile, sans « api_version » que l'enveloppe ajoute.
type View struct {
	UserID                   string   `json:"user_id"`
	DisplayName              string   `json:"display_name"`
	Level                    int      `json:"level"`
	XP                       int64    `json:"xp"`
	XPNextLevel              *int64   `json:"xp_next_level,omitempty"`
	UnlockedWeapons          []string `json:"unlocked_weapons"`
	BestStreak               int64    `json:"best_streak"`
	TotalKills               int64    `json:"total_kills"`
	ExcludedFromLeaderboards bool     `json:"excluded_from_leaderboards"`
}

// Service lit et crée les profils.
type Service struct {
	Store    Store
	Accounts Accounts
	Table    *progression.Table
}

// Load rend le profil stocké du joueur et le crée au premier appel. Deux premiers appels
// simultanés donnent le même profil : le perdant de la création relit celui du gagnant.
func (s *Service) Load(ctx context.Context, userID string) (*Stored, error) {
	for attempt := 0; attempt < 2; attempt++ {
		value, found, err := s.Store.Read(ctx, userID)
		if err != nil {
			return nil, fmt.Errorf("profile: lecture : %w", err)
		}
		if found {
			stored := &Stored{}
			if err := json.Unmarshal([]byte(value), stored); err != nil {
				return nil, fmt.Errorf("profile: objet stocké illisible : %w", err)
			}
			return stored, nil
		}
		fresh := &Stored{Level: 1, UnlockedWeapons: s.Table.UnlockedWeapons(1), Settings: json.RawMessage("{}")}
		data, err := json.Marshal(fresh)
		if err != nil {
			return nil, fmt.Errorf("profile: sérialisation : %w", err)
		}
		switch err := s.Store.Create(ctx, userID, string(data)); {
		case err == nil:
			return fresh, nil
		case !errors.Is(err, ErrExists):
			return nil, fmt.Errorf("profile: création : %w", err)
		}
	}
	return nil, errors.New("profile: profil signalé existant mais introuvable")
}

// Get rend le profil tel que le voit le client.
func (s *Service) Get(ctx context.Context, userID string) (*View, error) {
	stored, err := s.Load(ctx, userID)
	if err != nil {
		return nil, err
	}
	name, err := s.Accounts.DisplayName(ctx, userID)
	if err != nil {
		return nil, fmt.Errorf("profile: compte : %w", err)
	}
	level := s.Table.Level(stored.XP)
	view := &View{
		UserID: userID, DisplayName: name, Level: level, XP: stored.XP,
		UnlockedWeapons: s.Table.UnlockedWeapons(level),
		BestStreak:      stored.BestStreak, TotalKills: stored.TotalKills,
		ExcludedFromLeaderboards: stored.ExcludedFromLeaderboards,
	}
	if next, ok := s.Table.NextLevelXP(level); ok {
		view.XPNextLevel = &next
	}
	return view, nil
}

// HandleGetProfile est le handler de rpc_get_profile. Son entrée ne porte aucun champ.
func (s *Service) HandleGetProfile(ctx context.Context, userID string, _ []byte) (any, error) {
	return s.Get(ctx, userID)
}
