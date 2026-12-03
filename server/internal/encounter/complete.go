package encounter

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"regexp"
	"slices"
	"strings"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// completeInput est l'entrée de rpc_complete_encounter.
type completeInput struct {
	EncounterID string            `json:"encounter_id"`
	DurationMs  *int64            `json:"duration_ms"`
	ShotsFired  *int64            `json:"shots_fired"`
	Kills       []json.RawMessage `json:"kills"`
	DamageTaken int64             `json:"damage_taken"`
	Died        bool              `json:"died"`
}

var uuidPattern = regexp.MustCompile(`^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$`)

// decodeSummary lit et valide la forme du résumé : INVALID_ARGUMENT pour une entrée
// absente, mal formée ou hors bornes. La vraisemblance est jugée ensuite.
func decodeSummary(payload []byte) (id string, summary Summary, err error) {
	var input completeInput
	if err := rpc.Decode(payload, &input); err != nil {
		return "", summary, err
	}
	id = strings.ToLower(input.EncounterID)
	switch {
	case !uuidPattern.MatchString(id):
		return "", summary, rpc.Errorf(rpc.InvalidArgument, "encounter_id n'est pas un UUID")
	case input.DurationMs == nil || *input.DurationMs < 0:
		return "", summary, rpc.Errorf(rpc.InvalidArgument, "duration_ms est absent ou négatif")
	case input.ShotsFired == nil || *input.ShotsFired < 0:
		return "", summary, rpc.Errorf(rpc.InvalidArgument, "shots_fired est absent ou négatif")
	case input.DamageTaken < 0:
		return "", summary, rpc.Errorf(rpc.InvalidArgument, "damage_taken est négatif")
	}
	summary = Summary{DurationMs: *input.DurationMs, ShotsFired: *input.ShotsFired, DamageTaken: input.DamageTaken, Died: input.Died}
	for i, raw := range input.Kills {
		var kill Kill
		if !strings.HasPrefix(strings.TrimSpace(string(raw)), "{") {
			return "", summary, rpc.Errorf(rpc.InvalidArgument, "kills[%d] n'est pas un objet", i)
		}
		if err := rpc.Decode(raw, &kill); err != nil {
			return "", summary, err
		}
		if !slices.Contains(balance.WeaponIDs, kill.Weapon) || kill.AtMs < 0 {
			return "", summary, rpc.Errorf(rpc.InvalidArgument, "kills[%d] : arme inconnue ou at_ms négatif", i)
		}
		summary.Kills = append(summary.Kills, kill)
	}
	return id, summary, nil
}

// fingerprint rend l'empreinte d'un résumé : SHA-256 de sa forme décodée. Deux envois du
// même résumé ont la même empreinte quels que soient l'ordre des champs, les espaces et
// les champs inconnus de leur JSON.
func fingerprint(summary Summary) string {
	data, _ := json.Marshal(summary)
	sum := sha256.Sum256(data)
	return hex.EncodeToString(sum[:])
}

// outcome est la colonne encounters.result d'une rencontre terminée : la sortie rendue au
// client, ce que le résumé déclarait, et son empreinte.
type outcome struct {
	Output      Completed `json:"output"`
	Kills       int       `json:"kills"`
	DurationMs  int64     `json:"duration_ms"`
	ShotsFired  int64     `json:"shots_fired"`
	DamageTaken int64     `json:"damage_taken"`
	Died        bool      `json:"died"`
	// SummarySHA256 reconnaît le rejeu du même résumé (fingerprint).
	SummarySHA256 string `json:"summary_sha256"`
}

// HandleCompleteEncounter est le handler de rpc_complete_encounter.
//
// Une rencontre est réglée dans une seule transaction : le compte (en partage ; supprimé,
// UNAUTHENTICATED sans rien écrire), la rencontre puis l'état du joueur sont verrouillés, l'état et la vraisemblance sont jugés, puis tout est écrit
// d'un bloc :
//
//   - résumé vraisemblable : crédit de player_state (expérience, série, records, armes
//     prêtées), rencontre « completed » avec son résultat, kills ajoutés à cell_state,
//     projections notées dans derived_pending ;
//   - résumé invraisemblable : rencontre « rejected », ligne de plausibility_flags, fin de
//     la série, et exclusion des classements au nombre d'échecs de balance/ (3 en 24 h).
//     Pas de bannissement : le joueur continue de jouer et de progresser ;
//   - rencontre échue : « expired », fin de la série.
//
// De deux appels simultanés, le second attend le verrou et trouve la rencontre réglée :
// elle ne peut pas finir à la fois rejetée et créditée, ni créditée deux fois. Si la
// transaction échoue, rien n'a changé, et le rejeu de l'appel refait tout.
//
// Rejeu. Une rencontre « completed » rejouée par son joueur avec le même résumé rend la
// sortie d'origine, gardée dans result, sans rien créditer : un client dont la réponse
// s'est perdue retrouve son résultat. Avec un autre résumé : ALREADY_COMPLETED. Une
// rencontre « rejected » rend ALREADY_COMPLETED, une rencontre « expired » rend EXPIRED.
func (s *Service) HandleCompleteEncounter(ctx context.Context, userID string, payload []byte) (any, error) {
	id, summary, err := decodeSummary(payload)
	if err != nil {
		return nil, err
	}
	ctx, cancel := detach(ctx)
	defer cancel()
	limits := s.Balance.Progression.Plausibility
	var out Completed
	var refusal *rpc.Error
	var settled, excluded bool
	err = s.Store.Tx(ctx, func(tx Tx) error {
		refusal, settled, excluded = nil, false, false
		// Compte supprimé : rien n'est écrit (ordre des verrous de Tx : le compte d'abord).
		if exists, err := tx.Account(userID); err != nil {
			return fmt.Errorf("compte : %w", err)
		} else if !exists {
			refusal = errAccountGone()
			return nil
		}
		// La rencontre d'un autre joueur n'est pas verrouillée : elle est « inconnue ».
		record, found, err := tx.Encounter(id, userID)
		if err != nil {
			return fmt.Errorf("lecture : %w", err)
		}
		if !found || record.UserID != userID {
			refusal = rpc.Errorf(rpc.NotFound, "rencontre inconnue")
			return nil
		}
		if record.Status != StatusIssued {
			out, refusal, err = replay(record, summary)
			return err
		}
		state, _, err := tx.Player(userID)
		if err != nil {
			return fmt.Errorf("état du joueur : %w", err)
		}
		now := s.Now().UTC()
		kinds := []string{KindProfile}
		arsenals := s.arsenals(state, record.Composition, summary.Kills)
		violation := CheckPlausibility(s.Balance, record.Composition, summary, arsenals, now.Sub(record.IssuedAt).Milliseconds())
		switch {
		case now.After(record.ExpiresAt):
			// Échue sans avoir été complétée : abandon, la série se termine.
			state.EndStreak()
			if err := tx.Close(id, StatusExpired, nil, now, 0); err != nil {
				return fmt.Errorf("expiration : %w", err)
			}
			refusal = rpc.Errorf(rpc.Expired, "la rencontre a expiré")
		case violation != nil:
			detail, _ := json.Marshal(map[string]any{"encounter_id": id, "detail": violation.Detail})
			since := now.Add(-time.Duration(limits.FailureWindowHours) * time.Hour)
			failures, err := tx.Flag(userID, violation.Rule, detail, now, since)
			if err != nil {
				return fmt.Errorf("signalement : %w", err)
			}
			state.EndStreak()
			if failures >= limits.FailuresBeforeExclusion && !state.ExcludedFromLeaderboards {
				state.ExcludedFromLeaderboards, excluded = true, true
				kinds = append(kinds, KindWeekly, KindBestStreak)
			}
			if err := tx.Close(id, StatusRejected, nil, now, 0); err != nil {
				return fmt.Errorf("rejet : %w", err)
			}
			refusal = rpc.Errorf(rpc.Implausible, "résumé de combat invraisemblable (%s)", violation.Rule)
		default:
			if record.DeviceTier == TierUnranked {
				// Niveau D (ADR 0016) : expérience et série créditées, mais la série sort du
				// classement de la meilleure série ; la semaine ignore ses points (Snapshot).
				state.Unrank()
			}
			out = s.credit(state, record.Composition, summary)
			result, _ := json.Marshal(outcome{
				Output: out, Kills: len(summary.Kills), DurationMs: summary.DurationMs, ShotsFired: summary.ShotsFired,
				DamageTaken: summary.DamageTaken, Died: summary.Died, SummarySHA256: fingerprint(summary),
			})
			cellKills := 0
			if record.Cell != "" && len(summary.Kills) > 0 {
				cellKills = len(summary.Kills)
				killedAt := record.IssuedAt.Add(time.Duration(summary.DurationMs) * time.Millisecond)
				if err := s.Cells.RecordKillsIn(ctx, tx.Cells(), record.Cell, cellKills, killedAt); err != nil {
					return fmt.Errorf("kills de la cellule : %w", err)
				}
			}
			if err := tx.Close(id, StatusCompleted, result, now, cellKills); err != nil {
				return fmt.Errorf("fermeture : %w", err)
			}
			kinds = append(kinds, KindWeekly, KindBestStreak)
		}
		if err := tx.SavePlayer(state); err != nil {
			return fmt.Errorf("état du joueur : %w", err)
		}
		settled = true
		return tx.Enqueue(userID, kinds...)
	})
	if err != nil {
		return nil, fmt.Errorf("encounter: complétion : %w", err)
	}
	if excluded {
		s.Warn("compte %s exclu des classements : %d contrôles de vraisemblance échoués en %d h",
			userID, limits.FailuresBeforeExclusion, limits.FailureWindowHours)
	}
	if settled {
		s.project(ctx, userID)
	}
	if refusal != nil {
		return nil, refusal
	}
	return out, nil
}

// replay répond à la complétion d'une rencontre déjà réglée, sans rien écrire.
func replay(record Record, summary Summary) (Completed, *rpc.Error, error) {
	switch record.Status {
	case StatusExpired:
		return Completed{}, rpc.Errorf(rpc.Expired, "la rencontre a expiré"), nil
	case StatusCompleted:
		var result outcome
		if err := json.Unmarshal(record.Result, &result); err != nil {
			return Completed{}, nil, fmt.Errorf("résultat de %s illisible : %w", record.ID, err)
		}
		if result.SummarySHA256 == fingerprint(summary) {
			return result.Output, nil, nil
		}
	}
	return Completed{}, rpc.Errorf(rpc.AlreadyCompleted, "la rencontre a déjà été terminée (%s)", record.Status), nil
}
