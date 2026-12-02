package encounter

import (
	"context"
	"database/sql"
	"fmt"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
)

// Account est ce que l'export des données dit du compte Nakama d'un joueur.
type Account struct {
	DisplayName string
	CreatedAt   time.Time
	// Linked nomme les moyens de connexion (« device », « apple », « google »), sans aucun
	// identifiant.
	Linked []string
}

// Accounts lit un compte Nakama.
type Accounts interface {
	Account(ctx context.Context, userID string) (Account, error)
}

// Export est ce que les tables du jeu gardent d'un joueur (Store.Export).
type Export struct {
	// AccountExists est faux quand le compte du joueur a été supprimé : rien n'est rendu.
	AccountExists bool
	State         *profile.State // nil : le joueur n'a pas encore d'état
	Encounters    []ExportedEncounter
	Flags         []ExportedFlag
}

// ExportedEncounter est une rencontre du joueur dans l'export. Ni la graine ni la
// composition n'y sont : docs/rpc.md ne les prévoit pas.
type ExportedEncounter struct {
	ID       string
	IssuedAt time.Time
	Status   string
	Cell     string // vide : localisation refusée, ou cellule effacée après 24 h
	// Points est nil tant que la rencontre n'est pas « completed ».
	Points *int64
}

// ExportedFlag est un signalement de vraisemblance du joueur dans l'export.
type ExportedFlag struct {
	Rule      string
	CreatedAt time.Time
}

// exportOutput est la sortie de rpc_export_data, sans « api_version ».
type exportOutput struct {
	ExportedAt string          `json:"exported_at"`
	Account    exportAccount   `json:"account"`
	Profile    exportProfile   `json:"profile"`
	Encounters []exportEntry   `json:"encounters"`
	Flags      []exportFlagRow `json:"plausibility_flags"`
}

type exportAccount struct {
	UserID      string   `json:"user_id"`
	DisplayName string   `json:"display_name"`
	CreatedAt   string   `json:"created_at"`
	Linked      []string `json:"linked"`
}

type exportProfile struct {
	Level                    int      `json:"level"`
	XP                       int64    `json:"xp"`
	UnlockedWeapons          []string `json:"unlocked_weapons"`
	BestStreak               int64    `json:"best_streak"`
	TotalKills               int64    `json:"total_kills"`
	ExcludedFromLeaderboards bool     `json:"excluded_from_leaderboards"`
}

type exportEntry struct {
	EncounterID string `json:"encounter_id"`
	IssuedAt    string `json:"issued_at"`
	Status      string `json:"status"`
	Cell        string `json:"cell,omitempty"`
	Points      *int64 `json:"points,omitempty"`
}

type exportFlagRow struct {
	Rule      string `json:"rule"`
	CreatedAt string `json:"created_at"`
}

// HandleExportData est le handler de rpc_export_data (docs/rpc.md ; docs/spec.md,
// section 7) : tout ce que le serveur détient sur le joueur, et sur lui seul. Son entrée
// ne porte aucun champ.
//
// C'est une lecture : elle ne crée pas l'état d'un joueur qui n'en a pas (son profil est
// alors celui d'un compte neuf). La cellule d'une rencontre est absente quand elle a été
// effacée (après 24 h) ou n'a jamais été donnée ; « points » n'est présent que pour une
// rencontre terminée. Aucun identifiant de connexion n'est rendu, et surtout pas celui de
// l'appareil : seuls les moyens de connexion sont nommés.
//
// Compte supprimé (sa session peut rester acceptée par Nakama, voir Tx) : UNAUTHENTICATED.
func (s *Service) HandleExportData(ctx context.Context, userID string, _ []byte) (any, error) {
	data, err := s.Store.Export(ctx, userID)
	if err != nil {
		return nil, fmt.Errorf("encounter: export : %w", err)
	}
	if !data.AccountExists {
		return nil, errAccountGone()
	}
	account, err := s.Accounts.Account(ctx, userID)
	if err != nil {
		return nil, fmt.Errorf("encounter: export, compte : %w", err)
	}
	state := data.State
	if state == nil {
		state = &profile.State{UserID: userID}
	}
	level := s.Table.Level(state.XP)
	linked := account.Linked
	if linked == nil {
		linked = []string{}
	}
	out := exportOutput{
		ExportedAt: s.Now().UTC().Format(time.RFC3339),
		Account:    exportAccount{UserID: userID, DisplayName: account.DisplayName, CreatedAt: account.CreatedAt.UTC().Format(time.RFC3339), Linked: linked},
		Profile: exportProfile{
			Level: level, XP: state.XP, UnlockedWeapons: s.Table.UnlockedWeapons(level),
			BestStreak: state.BestStreak, TotalKills: state.TotalKills, ExcludedFromLeaderboards: state.ExcludedFromLeaderboards,
		},
		Encounters: make([]exportEntry, 0, len(data.Encounters)),
		Flags:      make([]exportFlagRow, 0, len(data.Flags)),
	}
	for _, e := range data.Encounters {
		out.Encounters = append(out.Encounters, exportEntry{
			EncounterID: e.ID, IssuedAt: e.IssuedAt.UTC().Format(time.RFC3339), Status: e.Status, Cell: e.Cell, Points: e.Points,
		})
	}
	for _, flagged := range data.Flags {
		out.Flags = append(out.Flags, exportFlagRow{Rule: flagged.Rule, CreatedAt: flagged.CreatedAt.UTC().Format(time.RFC3339)})
	}
	return out, nil
}

// Export implémente Store : trois lectures dans une transaction en lecture seule, sur un
// même instantané (REPEATABLE READ), toutes filtrées sur le joueur. Les rencontres
// d'escouade n'ont pas de joueur et n'y figurent pas.
func (s SQLStore) Export(ctx context.Context, userID string) (Export, error) {
	tx, err := s.DB.BeginTx(ctx, &sql.TxOptions{Isolation: sql.LevelRepeatableRead, ReadOnly: true})
	if err != nil {
		return Export{}, err
	}
	defer func() { _ = tx.Rollback() }()
	var data Export
	account := "$1::uuid IS NOT NULL" // sans table users : tout compte existe
	if present, err := s.usersTable(ctx); err != nil {
		return Export{}, err
	} else if present {
		account = "EXISTS (SELECT 1 FROM users WHERE id = $1::uuid)"
	}
	if err := tx.QueryRowContext(ctx, `SELECT `+account, userID).Scan(&data.AccountExists); err != nil || !data.AccountExists {
		return Export{}, err
	}
	if data.State, err = scanState(tx.QueryRowContext(ctx, `SELECT `+stateColumns+` FROM player_state WHERE user_id = $1::uuid`, userID), userID); err != nil {
		return Export{}, err
	}
	rows, err := tx.QueryContext(ctx, `SELECT id::text, issued_at, status, COALESCE(cell, ''),
			CASE WHEN status = 'completed' THEN (result->'output'->>'points')::bigint END
		FROM encounters WHERE user_id = $1::uuid ORDER BY issued_at, id`, userID)
	if err != nil {
		return Export{}, err
	}
	defer func() { _ = rows.Close() }()
	for rows.Next() {
		var e ExportedEncounter
		var points sql.NullInt64
		if err := rows.Scan(&e.ID, &e.IssuedAt, &e.Status, &e.Cell, &points); err != nil {
			return Export{}, err
		}
		if points.Valid {
			e.Points = &points.Int64
		}
		data.Encounters = append(data.Encounters, e)
	}
	if err := rows.Err(); err != nil {
		return Export{}, err
	}
	flags, err := tx.QueryContext(ctx, `SELECT rule, created_at FROM plausibility_flags WHERE user_id = $1::uuid ORDER BY created_at, id`, userID)
	if err != nil {
		return Export{}, err
	}
	defer func() { _ = flags.Close() }()
	for flags.Next() {
		var flagged ExportedFlag
		if err := flags.Scan(&flagged.Rule, &flagged.CreatedAt); err != nil {
			return Export{}, err
		}
		data.Flags = append(data.Flags, flagged)
	}
	return data, flags.Err()
}
