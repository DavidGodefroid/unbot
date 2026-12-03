// Package profile porte le profil du joueur (docs/spec.md, section 6) et le RPC
// rpc_get_profile (docs/rpc.md). Il ne dépend de Nakama que par les interfaces Store
// et Accounts.
//
// L'état du joueur qui fait foi est la table SQL player_state (State). L'objet de
// stockage Nakama « profile/profile » (Stored) n'en est qu'une copie, réécrite à chaque
// changement : il garde le modèle de données de la spec et sert l'export des données.
package profile

import (
	"context"
	"encoding/json"
	"fmt"

	"github.com/davidgodefroid/unbot/server/internal/progression"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// State est une ligne de player_state. XP fait foi : le niveau et les armes débloquées
// sont toujours recalculés à partir de lui.
type State struct {
	UserID string
	XP     int64
	// Streak est la série en cours, tenue par le serveur : elle avance à chaque rencontre
	// validée et retombe à zéro quand elle se termine (EndStreak).
	Streak score.Streak
	// LoanedWeapons liste les armes prêtées par les caisses d'arme de la série en cours :
	// le prêt dure jusqu'à la mort du joueur (annexe A) et finit avec la série.
	LoanedWeapons []string
	// BestStreak est le record des séries classées : celui du classement de la meilleure
	// série. Il suit la série en cours tant qu'elle est classée (KeepBest).
	BestStreak               int64
	TotalKills               int64
	ExcludedFromLeaderboards bool
	// StreakUnranked : la série en cours contient une rencontre de niveau D (ADR 0016) et
	// n'entre pas dans le classement de la meilleure série, jusqu'à sa fin.
	StreakUnranked bool
	// BestStreakGain est ce que la série en cours a ajouté au record : BestStreak le rend
	// si la série cesse d'être classée (Unrank). Nul hors série.
	BestStreakGain int64
}

// EndStreak termine la série en cours : robots, score, groupes détruits et armes prêtées.
// Le record (BestStreak) et l'expérience restent. La série suivante est classée.
func (p *State) EndStreak() {
	p.Streak = score.Streak{}
	p.LoanedWeapons = nil
	p.StreakUnranked = false
	p.BestStreakGain = 0
}

// KeepBest porte le score de la série en cours au record, si elle est classée.
func (p *State) KeepBest() {
	if !p.StreakUnranked && p.Streak.Score > p.BestStreak {
		p.BestStreakGain += p.Streak.Score - p.BestStreak
		p.BestStreak = p.Streak.Score
	}
}

// Unrank retire la série en cours du classement de la meilleure série : une rencontre de
// niveau D y a été jouée (ADR 0016). Le record revient à celui des séries terminées.
func (p *State) Unrank() {
	p.StreakUnranked = true
	p.BestStreak -= p.BestStreakGain
	p.BestStreakGain = 0
}

// States donne l'état d'un joueur.
type States interface {
	// LoadState rend l'état du joueur et le crée au premier appel.
	LoadState(ctx context.Context, userID string) (*State, error)
}

// Object est l'objet de stockage d'un joueur tel que le rend Store.Read.
type Object struct {
	Value string
	// ServerOnly est vrai si l'objet n'est ni lisible ni modifiable par les clients.
	// Un objet qui ne l'est pas n'a pas été écrit par le serveur : il n'est pas cru.
	ServerOnly bool
}

// Store range un objet JSON par joueur, illisible et non modifiable par les clients.
type Store interface {
	// Read rend l'objet du joueur ; found est faux s'il n'en a pas.
	Read(ctx context.Context, userID string) (object Object, found bool, err error)
	// Write écrit l'objet, réservé au serveur, à la place de celui qui existe.
	Write(ctx context.Context, userID, value string) error
}

// Accounts donne le pseudonyme d'un compte.
type Accounts interface {
	DisplayName(ctx context.Context, userID string) (string, error)
}

// Stored est l'objet de stockage du profil (docs/spec.md, « Modèle de données ») : une
// copie de State, avec le niveau et les armes qui s'en déduisent.
type Stored struct {
	XP                       int64           `json:"xp"`
	Level                    int             `json:"level"`
	UnlockedWeapons          []string        `json:"unlocked_weapons"`
	BestStreak               int64           `json:"best_streak"`
	TotalKills               int64           `json:"total_kills"`
	Settings                 json.RawMessage `json:"settings"`
	ExcludedFromLeaderboards bool            `json:"excluded_from_leaderboards"`
	Streak                   score.Streak    `json:"streak"`
	LoanedWeapons            []string        `json:"loaned_weapons,omitempty"`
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

// Service lit les profils et en tient la copie dans le stockage.
type Service struct {
	States   States
	Store    Store
	Accounts Accounts
	Table    *progression.Table
	// Warn, facultatif, journalise un objet de profil rejeté.
	Warn func(format string, args ...any)
}

// WriteProfile recopie l'état du joueur dans son objet de stockage. C'est une projection :
// l'objet est remplacé en entier, deux écritures du même état donnent le même objet.
// Seuls les réglages (« settings »), que player_state ne porte pas, sont repris de l'objet
// en place, s'il a bien été écrit par le serveur.
//
// Un objet qui n'est pas réservé au serveur, ou dont le contenu est illisible, n'est pas
// cru : il est remplacé. Les hooks de stockage du module empêchent un client d'en écrire
// un ; ce contrôle couvre un objet posé avant leur mise en place.
func (s *Service) WriteProfile(ctx context.Context, state *State) error {
	level := s.Table.Level(state.XP)
	stored := Stored{
		XP: state.XP, Level: level, UnlockedWeapons: s.Table.UnlockedWeapons(level),
		BestStreak: state.BestStreak, TotalKills: state.TotalKills, Settings: json.RawMessage("{}"),
		ExcludedFromLeaderboards: state.ExcludedFromLeaderboards, Streak: state.Streak, LoanedWeapons: state.LoanedWeapons,
	}
	object, found, err := s.Store.Read(ctx, state.UserID)
	if err != nil {
		return fmt.Errorf("profile: lecture : %w", err)
	}
	if found {
		if settings, reason := settingsOf(object); reason == "" {
			stored.Settings = settings
		} else if s.Warn != nil {
			s.Warn("profil de %s rejeté et recréé : %s", state.UserID, reason)
		}
	}
	data, err := json.Marshal(stored)
	if err != nil {
		return fmt.Errorf("profile: sérialisation : %w", err)
	}
	if err := s.Store.Write(ctx, state.UserID, string(data)); err != nil {
		return fmt.Errorf("profile: écriture : %w", err)
	}
	return nil
}

// settingsOf rend les réglages d'un objet de stockage ; reason dit pourquoi il est
// rejeté, vide s'il est cru.
func settingsOf(object Object) (settings json.RawMessage, reason string) {
	if !object.ServerOnly {
		return nil, "objet lisible ou modifiable par un client"
	}
	var stored Stored
	if err := json.Unmarshal([]byte(object.Value), &stored); err != nil {
		return nil, "contenu illisible : " + err.Error()
	}
	if len(stored.Settings) == 0 || stored.Settings[0] != '{' {
		return json.RawMessage("{}"), ""
	}
	return stored.Settings, ""
}

// Get rend le profil tel que le voit le client, lu dans player_state.
func (s *Service) Get(ctx context.Context, userID string) (*View, error) {
	state, err := s.States.LoadState(ctx, userID)
	if err != nil {
		return nil, err
	}
	name, err := s.Accounts.DisplayName(ctx, userID)
	if err != nil {
		return nil, fmt.Errorf("profile: compte : %w", err)
	}
	level := s.Table.Level(state.XP)
	view := &View{
		UserID: userID, DisplayName: name, Level: level, XP: state.XP,
		UnlockedWeapons: s.Table.UnlockedWeapons(level),
		BestStreak:      state.BestStreak, TotalKills: state.TotalKills,
		ExcludedFromLeaderboards: state.ExcludedFromLeaderboards,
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
