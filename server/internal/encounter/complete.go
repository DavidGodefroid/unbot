package encounter

import (
	"context"
	"encoding/json"
	"fmt"
	"regexp"
	"slices"
	"strings"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/profile"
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

// closedError rend l'erreur du contrat pour une rencontre qui n'est plus « issued » :
// terminée ou rejetée, elle l'a déjà été une fois ; sinon elle a expiré.
func closedError(status string) error {
	if status == StatusExpired {
		return rpc.Errorf(rpc.Expired, "la rencontre a expiré")
	}
	return rpc.Errorf(rpc.AlreadyCompleted, "la rencontre a déjà été terminée (%s)", status)
}

// HandleCompleteEncounter est le handler de rpc_complete_encounter.
//
// Une rencontre ne se termine qu'une fois : la fermeture est une mise à jour conditionnelle
// (Store.Close, « WHERE status = 'issued' ») que seul le premier de deux appels simultanés
// réussit ; l'autre reçoit ALREADY_COMPLETED et ne crédite rien. Le crédit suit la
// fermeture : profil (série, expérience, records) écrit d'un bloc à version constante,
// puis classements et kills de la cellule. Si l'écriture du profil échoue, la rencontre
// est rouverte et l'appel rend une panne interne : le client peut le rejouer. Un arrêt du
// serveur entre la fermeture et le profil fait donc perdre un crédit, sans jamais le
// doubler. Limite connue : si Nakama rend une erreur pour une écriture de profil qui a en
// réalité abouti, la rencontre rouverte peut être créditée une seconde fois.
// Les classements et la cellule sont dérivés du profil : leur échec est journalisé sans
// annuler le crédit (les points de la semaine d'une rencontre peuvent alors manquer).
func (s *Service) HandleCompleteEncounter(ctx context.Context, userID string, payload []byte) (any, error) {
	id, summary, err := decodeSummary(payload)
	if err != nil {
		return nil, err
	}
	record, found, err := s.Store.Get(ctx, id)
	if err != nil {
		return nil, fmt.Errorf("encounter: lecture : %w", err)
	}
	now := s.Now()
	switch {
	case !found || record.UserID != userID:
		return nil, rpc.Errorf(rpc.NotFound, "rencontre inconnue")
	case record.Status != StatusIssued:
		return nil, closedError(record.Status)
	case now.After(record.ExpiresAt):
		return nil, closedError(StatusExpired)
	}
	stored, err := s.Profiles.Load(ctx, userID)
	if err != nil {
		return nil, err
	}
	elapsedMs := now.Sub(record.IssuedAt).Milliseconds()
	arsenals := s.arsenals(stored, record.Composition, summary.Kills)
	if violation := CheckPlausibility(s.Balance, record.Composition, summary, arsenals, elapsedMs); violation != nil {
		return nil, s.reject(ctx, record, stored, violation)
	}
	closed, err := s.Store.Close(ctx, id, StatusCompleted)
	if err != nil {
		return nil, fmt.Errorf("encounter: fermeture : %w", err)
	}
	if !closed {
		return nil, s.lostRace(ctx, id)
	}
	var out Completed
	stored, err = s.Profiles.Update(ctx, userID, func(p *profile.Stored) error {
		out = s.credit(p, record.Composition, summary)
		return nil
	})
	if err != nil {
		if reopenErr := s.Store.Reopen(ctx, id); reopenErr != nil {
			s.Warn("rencontre %s fermée sans crédit, réouverture impossible : %v", id, reopenErr)
		}
		return nil, err
	}
	result, _ := json.Marshal(map[string]any{
		"output": out, "kills": len(summary.Kills), "duration_ms": summary.DurationMs,
		"shots_fired": summary.ShotsFired, "damage_taken": summary.DamageTaken, "died": summary.Died,
	})
	if err := s.Store.SetResult(ctx, id, result); err != nil {
		s.Warn("rencontre %s créditée, résultat non enregistré : %v", id, err)
	}
	if !stored.ExcludedFromLeaderboards {
		if err := s.Boards.Submit(ctx, userID, out.Points, stored.BestStreak); err != nil {
			s.Warn("classements de %s non écrits pour la rencontre %s : %v", userID, id, err)
		}
	}
	if record.Cell != "" && len(summary.Kills) > 0 {
		killedAt := record.IssuedAt.Add(time.Duration(summary.DurationMs) * time.Millisecond)
		if err := s.Cells.RecordKills(ctx, record.Cell, len(summary.Kills), killedAt); err != nil {
			s.Warn("kills de la rencontre %s non crédités à la cellule : %v", id, err)
		}
	}
	return out, nil
}

// lostRace rend l'erreur d'un appel devancé par un autre : l'état que la rencontre a pris.
func (s *Service) lostRace(ctx context.Context, id string) error {
	record, _, err := s.Store.Get(ctx, id)
	if err != nil {
		return fmt.Errorf("encounter: relecture : %w", err)
	}
	return closedError(record.Status)
}

// reject ferme une rencontre dont le résumé est invraisemblable : état « rejected », ligne
// dans plausibility_flags, et exclusion des classements quand le compte atteint le nombre
// d'échecs de balance/progression.json dans la fenêtre (3 en 24 h). Pas de bannissement :
// le joueur continue de jouer et de progresser.
func (s *Service) reject(ctx context.Context, record Record, stored *profile.Stored, violation *Violation) error {
	closed, err := s.Store.Close(ctx, record.ID, StatusRejected)
	if err != nil {
		return fmt.Errorf("encounter: rejet : %w", err)
	}
	if !closed {
		return s.lostRace(ctx, record.ID)
	}
	limits := s.Balance.Progression.Plausibility
	now := s.Now().UTC()
	detail, _ := json.Marshal(map[string]any{"encounter_id": record.ID, "detail": violation.Detail})
	failures, err := s.Store.Flag(ctx, record.UserID, violation.Rule, detail, now, now.Add(-time.Duration(limits.FailureWindowHours)*time.Hour))
	if err != nil {
		return fmt.Errorf("encounter: signalement : %w", err)
	}
	if failures >= limits.FailuresBeforeExclusion && !stored.ExcludedFromLeaderboards {
		if _, err := s.Profiles.Update(ctx, record.UserID, func(p *profile.Stored) error {
			p.ExcludedFromLeaderboards = true
			return nil
		}); err != nil {
			return err
		}
		s.Warn("compte %s exclu des classements : %d contrôles de vraisemblance échoués en %d h", record.UserID, failures, limits.FailureWindowHours)
		if err := s.Boards.Remove(ctx, record.UserID); err != nil {
			s.Warn("compte %s exclu, mais ses lignes de classement n'ont pas pu être retirées : %v", record.UserID, err)
		}
	}
	return rpc.Errorf(rpc.Implausible, "résumé de combat invraisemblable (%s)", violation.Rule)
}
