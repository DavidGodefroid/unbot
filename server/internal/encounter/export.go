package encounter

import (
	"context"
	"database/sql"
	"encoding/json"
	"fmt"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
)

// Account est ce que l'export des données dit du compte Nakama d'un joueur.
type Account struct {
	Username, DisplayName string
	CreatedAt, UpdatedAt  time.Time
	// Linked nomme les moyens de connexion (« device », « apple », « google »).
	Linked []string
	// DeviceCount est le nombre d'appareils liés. Leurs identifiants, comme ceux d'Apple
	// et de Google, sont des secrets de connexion, jamais rendus (ADR 0013).
	DeviceCount int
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
	// StateCreatedAt et StateUpdatedAt datent la ligne de player_state (nil sans état).
	StateCreatedAt, StateUpdatedAt *time.Time
	Encounters                     []ExportedEncounter
	Flags                          []ExportedFlag
	// Records et Objects viennent des tables de Nakama (vides sans elles).
	Records []ExportedRecord
	Objects []ExportedObject
}

// ExportedEncounter est une rencontre du joueur dans l'export : toutes les colonnes de sa
// ligne dans encounters.
type ExportedEncounter struct {
	ID        string
	MatchID   string // vide : rencontre seule
	IssuedAt  time.Time
	ExpiresAt time.Time
	// CompletedAt est nil tant que la rencontre n'est pas « completed ».
	CompletedAt *time.Time
	Status      string
	Cell        string // vide : localisation refusée, ou cellule effacée après 24 h
	Seed        int64
	Wave        int
	// Composition est le groupe délivré, nil une fois effacé avec la cellule.
	Composition json.RawMessage
	// Result est le résultat enregistré (résumé de combat, empreinte, sortie), nil sans
	// résultat.
	Result json.RawMessage
	// CellKillsApplied est le nombre de kills ajoutés à cell_state, nil sans.
	CellKillsApplied *int64
	// Points est nil tant que la rencontre n'est pas « completed ».
	Points *int64
	// DeviceTier est le niveau d'appareil de la demande, vide s'il n'a pas été gardé.
	DeviceTier string
}

// ExportedFlag est un signalement de vraisemblance du joueur dans l'export.
type ExportedFlag struct {
	Rule      string
	Detail    json.RawMessage // nil sans détail
	CreatedAt time.Time
}

// exportOutput est la sortie de rpc_export_data, sans « api_version ».
type exportOutput struct {
	ExportedAt string          `json:"exported_at"`
	Account    exportAccount   `json:"account"`
	Profile    exportProfile   `json:"profile"`
	Encounters []exportEntry   `json:"encounters"`
	Flags      []exportFlagRow `json:"plausibility_flags"`
	Records    []exportRecord  `json:"leaderboard_records"`
	Objects    []exportObject  `json:"storage_objects"`
}

// exportAccount est le compte dans l'export, sans secret de connexion (ADR 0013) : ni
// identifiant d'appareil, ni identifiant Apple ou Google, ni mot de passe.
type exportAccount struct {
	UserID      string   `json:"user_id"`
	DisplayName string   `json:"display_name"`
	Username    string   `json:"username"`
	CreatedAt   string   `json:"created_at"`
	UpdatedAt   string   `json:"updated_at"`
	Linked      []string `json:"linked"`
	DeviceCount int      `json:"device_count"`
}

type exportProfile struct {
	Level                    int          `json:"level"`
	XP                       int64        `json:"xp"`
	UnlockedWeapons          []string     `json:"unlocked_weapons"`
	BestStreak               int64        `json:"best_streak"`
	TotalKills               int64        `json:"total_kills"`
	ExcludedFromLeaderboards bool         `json:"excluded_from_leaderboards"`
	Streak                   exportStreak `json:"streak"`
	CreatedAt                string       `json:"created_at,omitempty"`
	UpdatedAt                string       `json:"updated_at,omitempty"`
}

// exportStreak est la série en cours : robots détruits, score, groupes détruits et armes
// prêtées jusqu'à sa fin.
type exportStreak struct {
	Kills         int      `json:"kills"`
	Score         int64    `json:"score"`
	Groups        int      `json:"groups"`
	LoanedWeapons []string `json:"loaned_weapons"`
	// Unranked n'y est, à vrai, que pour une série qui contient une rencontre de niveau D
	// et n'entre pas dans le classement de la meilleure série (ADR 0016).
	Unranked bool `json:"unranked,omitempty"`
}

type exportEntry struct {
	EncounterID      string          `json:"encounter_id"`
	IssuedAt         string          `json:"issued_at"`
	Status           string          `json:"status"`
	Cell             string          `json:"cell,omitempty"`
	Points           *int64          `json:"points,omitempty"`
	MatchID          string          `json:"match_id,omitempty"`
	Seed             int64           `json:"seed"`
	Wave             int             `json:"wave"`
	Composition      json.RawMessage `json:"composition,omitempty"`
	ExpiresAt        string          `json:"expires_at"`
	CompletedAt      string          `json:"completed_at,omitempty"`
	Result           json.RawMessage `json:"result,omitempty"`
	CellKillsApplied *int64          `json:"cell_kills_applied,omitempty"`
	DeviceTier       string          `json:"device_tier,omitempty"`
}

type exportFlagRow struct {
	Rule      string          `json:"rule"`
	CreatedAt string          `json:"created_at"`
	Detail    json.RawMessage `json:"detail,omitempty"`
}

// rfc3339 met une date au format des RPC ; vide pour nil.
func rfc3339(at *time.Time) string {
	if at == nil {
		return ""
	}
	return at.UTC().Format(time.RFC3339)
}

// HandleExportData est le handler de rpc_export_data (docs/rpc.md ; docs/spec.md,
// section 7) : tout ce que les tables du jeu gardent du joueur, et de lui seul, colonne
// par colonne. Son entrée ne porte aucun champ.
//
// C'est une lecture : elle ne crée pas l'état d'un joueur qui n'en a pas (son profil est
// alors celui d'un compte neuf, sans dates). La cellule et la composition d'une rencontre
// sont absentes quand elles ont été effacées (après 24 h) ou n'ont jamais été données ;
// « points », « completed_at », « result » et « cell_kills_applied » n'y sont que s'ils
// existent. Le compte est décrit par Accounts.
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
	loaned := state.LoanedWeapons
	if loaned == nil {
		loaned = []string{}
	}
	out := exportOutput{
		ExportedAt: s.Now().UTC().Format(time.RFC3339),
		Account: exportAccount{
			UserID: userID, DisplayName: account.DisplayName, Username: account.Username,
			CreatedAt: account.CreatedAt.UTC().Format(time.RFC3339), UpdatedAt: account.UpdatedAt.UTC().Format(time.RFC3339),
			Linked: linked, DeviceCount: account.DeviceCount,
		},
		Profile: exportProfile{
			Level: level, XP: state.XP, UnlockedWeapons: s.Table.UnlockedWeapons(level),
			BestStreak: state.BestStreak, TotalKills: state.TotalKills, ExcludedFromLeaderboards: state.ExcludedFromLeaderboards,
			Streak:    exportStreak{Kills: state.Streak.Kills, Score: state.Streak.Score, Groups: state.Streak.Groups, LoanedWeapons: loaned, Unranked: state.StreakUnranked},
			CreatedAt: rfc3339(data.StateCreatedAt), UpdatedAt: rfc3339(data.StateUpdatedAt),
		},
		Encounters: make([]exportEntry, 0, len(data.Encounters)),
		Flags:      make([]exportFlagRow, 0, len(data.Flags)),
	}
	for _, e := range data.Encounters {
		out.Encounters = append(out.Encounters, exportEntry{
			EncounterID: e.ID, IssuedAt: e.IssuedAt.UTC().Format(time.RFC3339), Status: e.Status, Cell: e.Cell, Points: e.Points,
			MatchID: e.MatchID, Seed: e.Seed, Wave: e.Wave, Composition: e.Composition, ExpiresAt: e.ExpiresAt.UTC().Format(time.RFC3339),
			CompletedAt: rfc3339(e.CompletedAt), Result: e.Result, CellKillsApplied: e.CellKillsApplied, DeviceTier: e.DeviceTier,
		})
	}
	for _, flagged := range data.Flags {
		out.Flags = append(out.Flags, exportFlagRow{Rule: flagged.Rule, CreatedAt: flagged.CreatedAt.UTC().Format(time.RFC3339), Detail: flagged.Detail})
	}
	out.Records, out.Objects = exportNakama(data)
	return out, nil
}

// Export implémente Store : lectures dans une transaction en lecture seule, sur un même
// instantané (REPEATABLE READ), toutes filtrées sur le joueur. Ses rencontres d'escouade
// (une ligne par joueur et par groupe, avec match_id) y figurent.
func (s SQLStore) Export(ctx context.Context, userID string) (Export, error) {
	tx, err := s.DB.BeginTx(ctx, &sql.TxOptions{Isolation: sql.LevelRepeatableRead, ReadOnly: true})
	if err != nil {
		return Export{}, err
	}
	defer func() { _ = tx.Rollback() }()
	var data Export
	account := "$1::uuid IS NOT NULL" // sans table users : tout compte existe
	nakama, err := s.usersTable(ctx)
	if err != nil {
		return Export{}, err
	} else if nakama {
		account = "EXISTS (SELECT 1 FROM users WHERE id = $1::uuid)"
	}
	if err := tx.QueryRowContext(ctx, `SELECT `+account, userID).Scan(&data.AccountExists); err != nil || !data.AccountExists {
		return Export{}, err
	}
	if data.State, err = scanState(tx.QueryRowContext(ctx, `SELECT `+stateColumns+` FROM player_state WHERE user_id = $1::uuid`, userID), userID); err != nil {
		return Export{}, err
	}
	if data.State != nil {
		var created, updated time.Time
		if err := tx.QueryRowContext(ctx, `SELECT created_at, updated_at FROM player_state WHERE user_id = $1::uuid`, userID).Scan(&created, &updated); err != nil {
			return Export{}, err
		}
		data.StateCreatedAt, data.StateUpdatedAt = &created, &updated
	}
	if data.Encounters, err = exportEncounters(ctx, tx, userID); err != nil {
		return Export{}, err
	}
	flags, err := tx.QueryContext(ctx, `SELECT rule, detail::text, created_at FROM plausibility_flags WHERE user_id = $1::uuid ORDER BY created_at, id`, userID)
	if err != nil {
		return Export{}, err
	}
	defer func() { _ = flags.Close() }()
	for flags.Next() {
		var flagged ExportedFlag
		var detail sql.NullString
		if err := flags.Scan(&flagged.Rule, &detail, &flagged.CreatedAt); err != nil {
			return Export{}, err
		}
		flagged.Detail = raw(detail)
		data.Flags = append(data.Flags, flagged)
	}
	if err := flags.Err(); err != nil || !nakama {
		return data, err
	}
	data.Records, data.Objects, err = readNakama(ctx, tx, userID)
	return data, err
}

// raw rend un JSON lu en base, nil s'il est NULL ou vaut l'objet vide.
func raw(value sql.NullString) json.RawMessage {
	if !value.Valid || value.String == "{}" || value.String == "null" {
		return nil
	}
	return json.RawMessage(value.String)
}

func exportEncounters(ctx context.Context, tx *sql.Tx, userID string) ([]ExportedEncounter, error) {
	rows, err := tx.QueryContext(ctx, `SELECT id::text, COALESCE(match_id, ''), issued_at, expires_at, completed_at, status,
			COALESCE(cell, ''), seed, wave, composition::text, result::text, cell_kills_applied, COALESCE(device_tier, ''),
			CASE WHEN status = 'completed' THEN (result->'output'->>'points')::bigint END
		FROM encounters WHERE user_id = $1::uuid ORDER BY issued_at, id`, userID)
	if err != nil {
		return nil, err
	}
	defer func() { _ = rows.Close() }()
	var out []ExportedEncounter
	for rows.Next() {
		var e ExportedEncounter
		var completed sql.NullTime
		var composition, result sql.NullString
		var applied, points sql.NullInt64
		if err := rows.Scan(&e.ID, &e.MatchID, &e.IssuedAt, &e.ExpiresAt, &completed, &e.Status, &e.Cell, &e.Seed, &e.Wave,
			&composition, &result, &applied, &e.DeviceTier, &points); err != nil {
			return nil, err
		}
		e.Composition, e.Result = raw(composition), raw(result)
		if completed.Valid {
			e.CompletedAt = &completed.Time
		}
		if applied.Valid {
			e.CellKillsApplied = &applied.Int64
		}
		if points.Valid {
			e.Points = &points.Int64
		}
		out = append(out, e)
	}
	return out, rows.Err()
}
