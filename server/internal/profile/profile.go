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
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// ErrConflict est rendue par Store.Write quand l'objet a changé depuis sa lecture.
var ErrConflict = errors.New("profile: le profil a changé entre la lecture et l'écriture")

// Object est l'objet de stockage d'un joueur tel que le rend Store.Read.
type Object struct {
	Value   string
	Version string
	// ServerOnly est vrai si l'objet n'est ni lisible ni modifiable par les clients.
	// Un objet qui ne l'est pas n'a pas été écrit par le serveur : il n'est pas cru.
	ServerOnly bool
}

// Store range un objet JSON par joueur, illisible et non modifiable par les clients.
type Store interface {
	// Read rend l'objet du joueur ; found est faux s'il n'en a pas.
	Read(ctx context.Context, userID string) (object Object, found bool, err error)
	// Write écrit l'objet, réservé au serveur, si sa version courante est ifVersion
	// (vide : seulement si le joueur n'a pas d'objet). Sinon il rend ErrConflict.
	Write(ctx context.Context, userID, value, ifVersion string) error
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
	// Streak est la série en cours, tenue par le serveur : elle avance à chaque rencontre
	// validée et retombe à zéro quand le joueur meurt. Elle vit dans le profil, écrit
	// d'un bloc avec l'expérience et les records, plutôt que dans une table à part.
	Streak score.Streak `json:"streak"`
	// LoanedWeapons liste les armes prêtées par les caisses d'arme de la série en cours :
	// le prêt dure jusqu'à la mort du joueur (annexe A) et finit avec la série.
	LoanedWeapons []string `json:"loaned_weapons,omitempty"`
}

// EndStreak termine la série en cours : robots, score, groupes détruits et armes prêtées.
// Le record (BestStreak) et l'expérience restent.
func (p *Stored) EndStreak() {
	p.Streak = score.Streak{}
	p.LoanedWeapons = nil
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
	// Warn, facultatif, journalise un profil rejeté.
	Warn func(format string, args ...any)
}

// Load rend le profil stocké du joueur et le crée au premier appel. Deux premiers appels
// simultanés donnent le même profil : le perdant de l'écriture relit celui du gagnant.
//
// Un objet qui n'est pas réservé au serveur, ou dont le contenu est invalide, n'est pas
// cru : il est remplacé par un profil neuf. Les hooks de stockage du module empêchent un
// client d'en écrire un ; ce contrôle couvre un objet posé avant leur mise en place.
func (s *Service) Load(ctx context.Context, userID string) (*Stored, error) {
	return s.Update(ctx, userID, nil)
}

// updateAttempts borne les reprises d'une écriture quand le profil change entre la
// lecture et l'écriture.
const updateAttempts = 8

// Update lit le profil (créé au besoin, comme Load), lui applique change, puis l'écrit à
// condition qu'il n'ait pas changé depuis la lecture ; sinon il relit et recommence :
// change peut donc être appelée plusieurs fois, sur un profil relu à chaque fois, et ne
// doit avoir aucun autre effet. Une erreur de change annule l'écriture et est rendue telle
// quelle. Le niveau et les armes stockés sont recalculés à partir de l'expérience.
func (s *Service) Update(ctx context.Context, userID string, change func(*Stored) error) (*Stored, error) {
	for range updateAttempts {
		object, found, err := s.Store.Read(ctx, userID)
		if err != nil {
			return nil, fmt.Errorf("profile: lecture : %w", err)
		}
		stored := &Stored{Level: 1, UnlockedWeapons: s.Table.UnlockedWeapons(1), Settings: json.RawMessage("{}")}
		ifVersion := ""
		if found {
			decoded, reason := decode(object)
			if reason == "" && change == nil {
				return decoded, nil
			}
			if reason == "" {
				stored = decoded
			} else if s.Warn != nil {
				s.Warn("profil de %s rejeté et recréé : %s", userID, reason)
			}
			ifVersion = object.Version
		}
		if change != nil {
			if err := change(stored); err != nil {
				return nil, err
			}
			stored.Level = s.Table.Level(stored.XP)
			stored.UnlockedWeapons = s.Table.UnlockedWeapons(stored.Level)
		}
		data, err := json.Marshal(stored)
		if err != nil {
			return nil, fmt.Errorf("profile: sérialisation : %w", err)
		}
		switch err := s.Store.Write(ctx, userID, string(data), ifVersion); {
		case err == nil:
			return stored, nil
		case !errors.Is(err, ErrConflict):
			return nil, fmt.Errorf("profile: écriture : %w", err)
		}
	}
	return nil, errors.New("profile: écritures concurrentes répétées, abandon")
}

// decode lit un objet de stockage ; reason dit pourquoi il est rejeté, vide s'il est cru.
func decode(object Object) (stored *Stored, reason string) {
	if !object.ServerOnly {
		return nil, "objet lisible ou modifiable par un client"
	}
	stored = &Stored{}
	if err := json.Unmarshal([]byte(object.Value), stored); err != nil {
		return nil, "contenu illisible : " + err.Error()
	}
	streak := stored.Streak
	if stored.XP < 0 || stored.BestStreak < 0 || stored.TotalKills < 0 || streak.Kills < 0 || streak.Score < 0 || streak.Groups < 0 {
		return nil, "expérience, série ou kills négatifs"
	}
	return stored, ""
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
