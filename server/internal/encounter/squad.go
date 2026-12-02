package encounter

import (
	"context"
	"crypto/sha256"
	"encoding/json"
	"errors"
	"fmt"
	"slices"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// Événements d'un joueur pendant un groupe d'escouade (SquadEvent.Kind).
const (
	SquadKill   = "kill"   // il a détruit un robot de type RobotType
	SquadAssist = "assist" // un coéquipier a détruit un robot en marquant ShooterPoints
	SquadDied   = "died"   // fin de son temps à terre sans relève : la série se termine
	SquadLoan   = "loan"   // il a ramassé une caisse qui lui prête Weapon
)

// SquadEvent est un événement vu par le serveur de match, dans l'ordre où il est arrivé.
type SquadEvent struct {
	Kind          string
	RobotType     string
	ShooterPoints int
	Weapon        string
}

// SquadPlayer est un joueur à régler et ses événements du groupe.
type SquadPlayer struct {
	UserID string
	Events []SquadEvent
}

// SquadWave est un groupe d'escouade terminé, ou interrompu par la fermeture du match.
type SquadWave struct {
	MatchID     string
	Wave        int
	Seed        uint64
	Cell        string
	Composition Composition
	StartedAt   time.Time
	EndedAt     time.Time
	// Destroyed : tous les robots du groupe ont été détruits. Le groupe compte alors dans la
	// série des joueurs qui ne sont pas morts pendant qu'il durait.
	Destroyed bool
	Players   []SquadPlayer
}

// errSettled annule la transaction d'un règlement déjà fait par une autre.
var errSettled = errors.New("encounter: groupe d'escouade déjà réglé")

// SquadEncounterID rend l'identifiant de la ligne de encounters d'un joueur pour un groupe
// d'escouade : un UUID dérivé de (match, groupe, joueur). Le même règlement rejoué retombe
// sur la même ligne et ne crédite rien deux fois.
func SquadEncounterID(matchID string, wave int, userID string) string {
	sum := sha256.Sum256(fmt.Appendf(nil, "unbot-squad\x00%s\x00%d\x00%s", matchID, wave, userID))
	sum[6] = sum[6]&0x0f | 0x80 // version 8 (RFC 9562) : construction propre à l'application
	sum[8] = sum[8]&0x3f | 0x80
	return fmt.Sprintf("%x-%x-%x-%x-%x", sum[0:4], sum[4:6], sum[6:8], sum[8:10], sum[10:16])
}

// SettleSquad crédite score et expérience de chaque joueur d'un groupe d'escouade, par le
// même règlement que le solo (ADR 0005) : une transaction par joueur, qui verrouille son
// compte, sa ligne de rencontre puis son état, écrit une rencontre « completed » rattachée
// au match (match_id) et note ses projections. Le serveur de match a vu tout le combat :
// aucun contrôle de vraisemblance. Rejouer un règlement ne change rien. Rend la première
// erreur ; les joueurs suivants sont quand même réglés.
func (s *Service) SettleSquad(ctx context.Context, wave SquadWave) error {
	var errs []error
	for _, player := range wave.Players {
		if err := s.settleSquadPlayer(ctx, wave, player); err != nil {
			errs = append(errs, fmt.Errorf("encounter: règlement de %s, groupe %d : %w", player.UserID, wave.Wave, err))
		}
	}
	return errors.Join(errs...)
}

func (s *Service) settleSquadPlayer(ctx context.Context, wave SquadWave, player SquadPlayer) error {
	id := SquadEncounterID(wave.MatchID, wave.Wave, player.UserID)
	settled := false
	err := s.Store.Tx(ctx, func(tx Tx) error {
		settled = false
		if exists, err := tx.Account(player.UserID); err != nil || !exists {
			return err // compte supprimé : rien n'est écrit
		}
		if _, found, err := tx.Encounter(id, player.UserID); err != nil || found {
			return err
		}
		state, _, err := tx.Player(player.UserID)
		if err != nil {
			return fmt.Errorf("état du joueur : %w", err)
		}
		out, kills := s.creditSquad(state, player.Events, wave.Destroyed)
		result, _ := json.Marshal(outcome{Output: out, Kills: kills, DurationMs: wave.EndedAt.Sub(wave.StartedAt).Milliseconds()})
		cellKills := 0
		if wave.Cell != "" && kills > 0 {
			cellKills = kills
			if err := s.Cells.RecordKillsIn(ctx, tx.Cells(), wave.Cell, kills, wave.EndedAt); err != nil {
				return fmt.Errorf("kills de la cellule : %w", err)
			}
		}
		record := Record{
			ID: id, UserID: player.UserID, MatchID: wave.MatchID, Cell: wave.Cell, Seed: wave.Seed, Wave: wave.Wave,
			Composition: wave.Composition, IssuedAt: wave.StartedAt.UTC(), ExpiresAt: wave.EndedAt.UTC(), Status: StatusCompleted, Result: result,
		}
		if inserted, err := tx.InsertSquad(record, s.Now().UTC(), cellKills); err != nil {
			return fmt.Errorf("insertion : %w", err)
		} else if !inserted {
			return errSettled // réglé entre-temps par une autre transaction : tout est annulé
		}
		if err := tx.SavePlayer(state); err != nil {
			return fmt.Errorf("état du joueur : %w", err)
		}
		settled = true
		return tx.Enqueue(player.UserID, KindProfile, KindWeekly, KindBestStreak)
	})
	if errors.Is(err, errSettled) {
		err = nil
	}
	if err == nil && settled {
		s.project(ctx, player.UserID)
	}
	return err
}

// creditSquad applique les événements d'un joueur à son état, dans l'ordre, avec les règles
// de StreakScore et Progression (Game.Core) : un kill rapporte les points de son type
// multipliés par la série en cours ; une assistance, la part d'assistance des points du
// tireur, sans faire monter le multiplicateur ; la mort termine la série (record gardé) et
// les armes prêtées. Rend la sortie et le nombre de kills.
func (s *Service) creditSquad(p *profile.State, events []SquadEvent, destroyed bool) (Completed, int) {
	before := s.Table.UnlockedWeapons(s.Table.Level(p.XP))
	var out Completed
	kills, died := 0, false
	for _, event := range events {
		points := 0
		switch event.Kind {
		case SquadKill:
			points = p.Streak.RegisterKill(s.Rules, event.RobotType)
			kills++
		case SquadAssist:
			points = p.Streak.RegisterAssist(s.Rules, event.ShooterPoints)
		case SquadLoan:
			if !slices.Contains(p.LoanedWeapons, event.Weapon) {
				p.LoanedWeapons = append(p.LoanedWeapons, event.Weapon)
			}
		case SquadDied:
			p.BestStreak = max(p.BestStreak, p.Streak.Score)
			out.StreakScore = p.Streak.Score
			p.EndStreak()
			died = true
		}
		out.Points += int64(points)
		p.XP = score.AddXP(p.XP, s.Rules.XP(points))
	}
	p.TotalKills += int64(kills)
	p.BestStreak = max(p.BestStreak, p.Streak.Score)
	if !died || p.Streak.Score > 0 {
		out.StreakScore = p.Streak.Score
	}
	if destroyed && !died {
		p.Streak.Groups++
	}
	out.XPTotal, out.Level = p.XP, s.Table.Level(p.XP)
	out.Multiplier = s.Rules.Multiplier(p.Streak.Kills)
	out.Unlocked = []string{}
	for _, weapon := range s.Table.UnlockedWeapons(out.Level) {
		if !slices.Contains(before, weapon) {
			out.Unlocked = append(out.Unlocked, weapon)
		}
	}
	return out, kills
}
