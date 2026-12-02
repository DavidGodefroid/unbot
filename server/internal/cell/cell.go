// Package cell porte l'état des cellules du monde permanent (table cell_state) et le RPC
// rpc_enter_cell (docs/rpc.md). Le serveur ne reçoit et ne stocke que des index H3,
// jamais de coordonnées.
package cell

import (
	"context"
	"fmt"
	"time"

	"github.com/uber/h3-go/v4"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/threat"
)

// indexLength est la longueur d'un index H3 de cellule en hexadécimal.
const indexLength = 15

// Store est l'accès à la table cell_state.
type Store interface {
	// Kills rend kills_in_period pour (cell, periodStart), 0 si la ligne n'existe pas.
	Kills(ctx context.Context, cell string, periodStart time.Time) (int, error)
	// Ensure crée la ligne (cell, periodStart) avec threatLevel si elle n'existe pas, et
	// rend la menace stockée : celle du premier arrivé quand deux appels se croisent.
	// Une ligne existante n'est jamais réécrite.
	Ensure(ctx context.Context, cell string, periodStart time.Time, threatLevel int) (int, error)
	// AddKills ajoute kills à kills_in_period d'une ligne existante.
	AddKills(ctx context.Context, cell string, periodStart time.Time, kills int) error
	// PurgeBefore supprime les lignes dont la période commence avant cutoff.
	PurgeBefore(ctx context.Context, cutoff time.Time) (int64, error)
}

// Config reprend les réglages de balance/spawn.json et balance/progression.json.
type Config struct {
	MinThreat, MaxThreat int
	Period               time.Duration
	KillsBonusThreshold  int
	H3Resolution         int
	Retention            time.Duration
	// Salt est le sel secret de la menace (ADR 0013), qui ne vient pas de balance/.
	Salt string
}

// ConfigFrom extrait les réglages des cellules de balance/, avec le sel de la menace.
func ConfigFrom(cfg *balance.Config, salt string) Config {
	return Config{
		Salt:      salt,
		MinThreat: cfg.Spawn.Threat.Min, MaxThreat: cfg.Spawn.Threat.Max,
		Period:              time.Duration(cfg.Spawn.Threat.PeriodMinutes) * time.Minute,
		KillsBonusThreshold: cfg.Spawn.Threat.KillsBonusThreshold,
		H3Resolution:        cfg.Spawn.Cell.H3Resolution,
		Retention:           time.Duration(cfg.Progression.Plausibility.CellStateRetentionMinutes) * time.Minute,
	}
}

// Service calcule la menace des cellules. Now est l'horloge du serveur.
type Service struct {
	Store  Store
	Config Config
	Now    func() time.Time
}

// State est la sortie de rpc_enter_cell, sans « api_version » que l'enveloppe ajoute.
type State struct {
	Cell         string `json:"cell"`
	ThreatLevel  int    `json:"threat_level"`
	PeriodEndsAt string `json:"period_ends_at"`
}

// Validate vérifie que cell est un index H3 de cellule valide à la résolution voulue,
// écrit sur 15 chiffres hexadécimaux minuscules.
func Validate(cell string, resolution int) error {
	if len(cell) != indexLength {
		return rpc.Errorf(rpc.InvalidArgument, "cell doit compter %d caractères, reçu %d", indexLength, len(cell))
	}
	for _, c := range []byte(cell) {
		if (c < '0' || c > '9') && (c < 'a' || c > 'f') {
			return rpc.Errorf(rpc.InvalidArgument, "cell doit être en hexadécimal minuscule")
		}
	}
	index := h3.CellFromString(cell)
	if !index.IsValid() {
		return rpc.Errorf(rpc.InvalidArgument, "cell n'est pas un index H3 de cellule valide")
	}
	if got := index.Resolution(); got != resolution {
		return rpc.Errorf(rpc.InvalidArgument, "cell est de résolution %d, attendu %d", got, resolution)
	}
	return nil
}

// Threat rend la menace de la cellule pour la période en cours et la fin de cette période.
// La ligne cell_state est créée à la demande.
func (s *Service) Threat(ctx context.Context, cell string) (level int, periodEnd time.Time, err error) {
	level, start, err := s.threatAt(ctx, cell, s.Now())
	return level, start.Add(s.Config.Period), err
}

// threatAt rend la menace de la cellule pour la période qui contient at, et le début de
// cette période.
//
// La valeur écrite à la création de la ligne fait foi pour toute la période : elle est
// calculée une fois, à partir du tirage et des kills de la période précédente connus à
// cet instant, puis relue telle quelle. Des kills crédités ensuite à la période
// précédente (rencontre validée juste après la frontière) ne la changent plus ; c'est ce
// qui garantit que deux joueurs voient la même menace pendant toute la période.
func (s *Service) threatAt(ctx context.Context, cell string, at time.Time) (level int, start time.Time, err error) {
	if err := Validate(cell, s.Config.H3Resolution); err != nil {
		return 0, time.Time{}, err
	}
	start = threat.PeriodStart(at, s.Config.Period)
	previousKills, err := s.Store.Kills(ctx, cell, start.Add(-s.Config.Period))
	if err != nil {
		return 0, start, fmt.Errorf("cell: kills de la période précédente : %w", err)
	}
	base := threat.Base(s.Config.Salt, cell, start, s.Config.MinThreat, s.Config.MaxThreat)
	computed := threat.WithBonus(base, previousKills, s.Config.KillsBonusThreshold, s.Config.MaxThreat)
	level, err = s.Store.Ensure(ctx, cell, start, computed)
	if err != nil {
		return 0, start, fmt.Errorf("cell: état de la cellule : %w", err)
	}
	return level, start, nil
}

// RecordKills ajoute kills robots détruits à la cellule, pour la période qui contient
// killedAt, l'instant du kill : une rencontre validée juste après xx:00 ou xx:30 crédite
// la période où les robots sont tombés. Un instant futur est ramené à l'heure du serveur.
// La période suivante en tire son bonus, si sa ligne n'existe pas encore (voir threatAt).
func (s *Service) RecordKills(ctx context.Context, cell string, kills int, killedAt time.Time) error {
	return s.RecordKillsIn(ctx, s.Store, cell, kills, killedAt)
}

// RecordKillsIn fait comme RecordKills, en écrivant par store : celui d'une transaction
// y inscrit les écritures, et la complétion d'une rencontre crédite ainsi sa cellule d'un
// bloc avec le reste.
func (s *Service) RecordKillsIn(ctx context.Context, store Store, cell string, kills int, killedAt time.Time) error {
	if kills < 0 {
		return fmt.Errorf("cell: nombre de kills négatif : %d", kills)
	}
	if now := s.Now(); killedAt.After(now) {
		killedAt = now
	}
	in := Service{Store: store, Config: s.Config, Now: s.Now}
	_, start, err := in.threatAt(ctx, cell, killedAt)
	if err != nil {
		return err
	}
	if err := store.AddKills(ctx, cell, start, kills); err != nil {
		return fmt.Errorf("cell: ajout de kills : %w", err)
	}
	return nil
}

// ThreatAt rend la menace que la cellule avait à l'instant at : celle de la ligne
// cell_state de sa période, créée à la demande.
func (s *Service) ThreatAt(ctx context.Context, cell string, at time.Time) (int, error) {
	level, _, err := s.threatAt(ctx, cell, at)
	return level, err
}

// Purge supprime les lignes cell_state plus vieilles que la durée de rétention et rend
// leur nombre.
func (s *Service) Purge(ctx context.Context) (int64, error) {
	return s.Store.PurgeBefore(ctx, s.Now().Add(-s.Config.Retention))
}

// HandleEnterCell est le handler de rpc_enter_cell.
func (s *Service) HandleEnterCell(ctx context.Context, _ string, payload []byte) (any, error) {
	var input struct {
		Cell string `json:"cell"`
	}
	if err := rpc.Decode(payload, &input); err != nil {
		return nil, err
	}
	level, periodEnd, err := s.Threat(ctx, input.Cell)
	if err != nil {
		return nil, err
	}
	return State{Cell: input.Cell, ThreatLevel: level, PeriodEndsAt: periodEnd.Format(time.RFC3339)}, nil
}
