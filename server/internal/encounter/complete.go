package encounter

import (
	"context"
	"encoding/json"
	"errors"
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
// terminée ou rejetée, elle l'a déjà été une fois ; sinon elle a expiré ou a été
// abandonnée pour une autre.
func closedError(status string) error {
	if status == StatusExpired {
		return rpc.Errorf(rpc.Expired, "la rencontre a expiré")
	}
	return rpc.Errorf(rpc.AlreadyCompleted, "la rencontre a déjà été terminée (%s)", status)
}

// HandleCompleteEncounter est le handler de rpc_complete_encounter.
//
// La complétion est idempotente et sans perte. Une fois l'entrée validée, elle ne dépend
// plus de la connexion du client (detach), et ses écritures vont dans cet ordre :
//
//  1. le profil : expérience, série et records, avec le marqueur de la rencontre
//     (profile.Stored.Settled) et son résultat, dans une seule écriture versionnée. C'est
//     elle qui crédite ; de deux appels simultanés, un seul la fait, l'autre lit le marqueur ;
//  2. la rencontre : état « completed » et résultat (Store.Close) ;
//  3. les classements et les kills de la cellule (catchUp), rattrapés plus tard s'ils échouent.
//
// Un arrêt entre 1 et 2 laisse une rencontre « issued » déjà créditée : le rejeu de
// l'appel la trouve dans le profil, ne recrédite rien, finit de la fermer et rend la même
// sortie ; à défaut de rejeu, la demande de rencontre suivante ou la tâche de rétention la
// ferment. Rejouer une rencontre « completed » rend ALREADY_COMPLETED.
func (s *Service) HandleCompleteEncounter(ctx context.Context, userID string, payload []byte) (any, error) {
	id, summary, err := decodeSummary(payload)
	if err != nil {
		return nil, err
	}
	ctx, cancel := detach(ctx)
	defer cancel()
	record, found, err := s.Store.Get(ctx, id)
	if err != nil {
		return nil, fmt.Errorf("encounter: lecture : %w", err)
	}
	if !found || record.UserID != userID {
		return nil, rpc.Errorf(rpc.NotFound, "rencontre inconnue")
	}
	stored, err := s.Profiles.Load(ctx, userID)
	if err != nil {
		return nil, err
	}
	if settlement, settled := stored.Settlement(id); settled {
		return s.resume(ctx, record, settlement, stored)
	}
	now := s.Now()
	switch {
	case record.Status != StatusIssued:
		return nil, closedError(record.Status)
	case now.After(record.ExpiresAt):
		return nil, closedError(StatusExpired)
	}
	elapsedMs := now.Sub(record.IssuedAt).Milliseconds()
	arsenals := s.arsenals(stored, record.Composition, summary.Kills)
	if violation := CheckPlausibility(s.Balance, record.Composition, summary, arsenals, elapsedMs); violation != nil {
		return nil, s.reject(ctx, record, violation)
	}
	var out Completed
	var result []byte
	var earlier profile.Settlement
	stored, err = s.Profiles.Update(ctx, userID, func(p *profile.Stored) error {
		// Un autre appel a réglé la rencontre entre-temps : rien à écrire.
		if settlement, settled := p.Settlement(id); settled {
			earlier = settlement
			return errUnchanged
		}
		out = s.credit(p, record.Composition, summary)
		result, _ = json.Marshal(outcome{
			Output: out, Kills: len(summary.Kills), DurationMs: summary.DurationMs, ShotsFired: summary.ShotsFired,
			DamageTaken: summary.DamageTaken, Died: summary.Died, BestStreak: p.BestStreak,
			BoardsPending: out.Points > 0 || p.BestStreak > 0,
			CellPending:   record.Cell != "" && len(summary.Kills) > 0,
		})
		p.Settle(id, result)
		return nil
	})
	if errors.Is(err, errUnchanged) {
		if stored, err = s.Profiles.Load(ctx, userID); err != nil {
			return nil, err
		}
		return s.resume(ctx, record, earlier, stored)
	}
	if err != nil {
		return nil, err
	}
	// Le crédit est acquis. Si la fermeture échoue, le marqueur du profil la fera aboutir.
	closed, err := s.Store.Close(ctx, id, StatusCompleted, result)
	if err != nil {
		s.Warn("rencontre %s créditée, fermeture en attente : %v", id, err)
	}
	if closed {
		s.catchUp(ctx, stored, Derived{Ref: Ref{id, userID}, Cell: record.Cell, IssuedAt: record.IssuedAt, Result: result})
	}
	return out, nil
}

// resume traite une rencontre que le profil a déjà réglée. Créditée et pas encore fermée
// (l'appel précédent a été interrompu) : elle est fermée avec le résultat gardé dans le
// profil, et la sortie d'origine est rendue, sans second crédit. Déjà fermée : c'est un
// rejeu, ALREADY_COMPLETED. Réglée sans crédit (abandonnée, expirée, rejetée) : l'erreur
// de son état, après l'avoir fermée si elle ne l'était pas.
func (s *Service) resume(ctx context.Context, record Record, settlement profile.Settlement, stored *profile.Stored) (any, error) {
	if len(settlement.Result) == 0 {
		if record.Status != StatusIssued {
			return nil, closedError(record.Status)
		}
		if _, err := s.Store.Close(ctx, record.ID, StatusExpired, nil); err != nil {
			return nil, fmt.Errorf("encounter: fermeture : %w", err)
		}
		return nil, closedError(StatusExpired)
	}
	closed, err := s.Store.Close(ctx, record.ID, StatusCompleted, settlement.Result)
	if err != nil {
		return nil, fmt.Errorf("encounter: fermeture : %w", err)
	}
	if !closed {
		return nil, closedError(StatusCompleted)
	}
	var result outcome
	if err := json.Unmarshal(settlement.Result, &result); err != nil {
		return nil, fmt.Errorf("encounter: résultat de %s illisible : %w", record.ID, err)
	}
	s.catchUp(ctx, stored, Derived{Ref: Ref{record.ID, record.UserID}, Cell: record.Cell, IssuedAt: record.IssuedAt, Result: settlement.Result})
	return result.Output, nil
}

// reject ferme une rencontre dont le résumé est invraisemblable. L'état « rejected » et
// la ligne de plausibility_flags sont écrits dans une même transaction (Store.Reject) :
// une coupure ne peut pas laisser l'un sans l'autre. Le profil suit : une rencontre
// rejetée n'est pas complétée, elle termine la série comme une mort ; et le compte est
// exclu des classements quand il atteint le nombre d'échecs de balance/progression.json
// dans la fenêtre (3 en 24 h). Pas de bannissement : le joueur continue de jouer et de
// progresser. Si l'écriture du profil échoue, l'appel rend une panne interne ; le rejet
// tient, et la tâche de rétention refait l'exclusion.
func (s *Service) reject(ctx context.Context, record Record, violation *Violation) error {
	limits := s.Balance.Progression.Plausibility
	now := s.Now().UTC()
	detail, _ := json.Marshal(map[string]any{"encounter_id": record.ID, "detail": violation.Detail})
	ref := Ref{ID: record.ID, UserID: record.UserID}
	rejected, failures, err := s.Store.Reject(ctx, ref, violation.Rule, detail, now, now.Add(-time.Duration(limits.FailureWindowHours)*time.Hour))
	if err != nil {
		return fmt.Errorf("encounter: rejet : %w", err)
	}
	if !rejected {
		// Devancé par un autre appel : l'erreur de l'état que la rencontre a pris.
		latest, _, err := s.Store.Get(ctx, record.ID)
		if err != nil {
			return fmt.Errorf("encounter: relecture : %w", err)
		}
		return closedError(latest.Status)
	}
	if _, err := s.forfeit(ctx, record.UserID, []string{record.ID}, failures >= limits.FailuresBeforeExclusion); err != nil {
		return err
	}
	return rpc.Errorf(rpc.Implausible, "résumé de combat invraisemblable (%s)", violation.Rule)
}
