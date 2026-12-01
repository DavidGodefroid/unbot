package encounter

import (
	"context"
	"fmt"
	"io"
	"math"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/progression"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// requestWindow est la fenêtre de la limite de demandes : max_requests_per_hour compte par heure.
const requestWindow = time.Hour

// soloPlayers est le nombre de joueurs d'une rencontre en solo.
const soloPlayers = 1

// Profiles est la partie de profile.Service dont les rencontres ont besoin.
type Profiles interface {
	Load(ctx context.Context, userID string) (*profile.Stored, error)
	Update(ctx context.Context, userID string, change func(*profile.Stored) error) (*profile.Stored, error)
}

// Cells est la partie de cell.Service dont les rencontres ont besoin.
type Cells interface {
	Threat(ctx context.Context, cell string) (level int, periodEnd time.Time, err error)
	RecordKills(ctx context.Context, cell string, kills int, killedAt time.Time) error
}

// Boards écrit les classements (hebdomadaire et meilleure série).
type Boards interface {
	// Submit ajoute weeklyPoints au classement de la semaine et propose bestStreak au
	// classement de la meilleure série, qui ne garde que le plus haut.
	Submit(ctx context.Context, userID string, weeklyPoints, bestStreak int64) error
	// Remove retire le joueur des deux classements.
	Remove(ctx context.Context, userID string) error
}

// Service délivre et termine les rencontres en solo.
type Service struct {
	Store    Store
	Profiles Profiles
	Cells    Cells
	Boards   Boards
	Balance  *balance.Config
	Table    *progression.Table
	Rules    score.Rules
	// Now est l'horloge du serveur ; Entropy une source cryptographique (crypto/rand.Reader).
	Now     func() time.Time
	Entropy io.Reader
	// Warn journalise ce qui demande l'attention de l'exploitant : compte exclu des
	// classements, écriture dérivée en échec.
	Warn func(format string, args ...any)
}

// requestInput est l'entrée de rpc_request_encounter.
type requestInput struct {
	Cell           string   `json:"cell"`
	PlayableAreaM2 *float64 `json:"playable_area_m2"`
	DeviceTier     string   `json:"device_tier"`
}

// Issued est la sortie de rpc_request_encounter, sans « api_version ».
type Issued struct {
	EncounterID string         `json:"encounter_id"`
	Seed        uint64         `json:"seed"`
	ThreatLevel int            `json:"threat_level"`
	Wave        int            `json:"wave"`
	Robots      []spawn.Robot  `json:"robots"`
	Pickups     []spawn.Pickup `json:"pickups"`
	ExpiresAt   string         `json:"expires_at"`
}

// HandleRequestEncounter est le handler de rpc_request_encounter.
//
// Un joueur n'a qu'une rencontre en cours : en demander une nouvelle abandonne la
// précédente si elle n'a pas été complétée, ce qui termine sa série (score, robots,
// groupes détruits, armes prêtées), et la nouvelle repart en « wave » 1. La fermeture des
// anciennes et l'enregistrement de la nouvelle forment une transaction (Store.Issue) ; la
// série est ensuite remise à zéro dans le profil. Un arrêt du serveur entre les deux
// laisse la série en place : la demande suivante ne le rattrape pas.
func (s *Service) HandleRequestEncounter(ctx context.Context, userID string, payload []byte) (any, error) {
	var input requestInput
	if err := rpc.Decode(payload, &input); err != nil {
		return nil, err
	}
	if input.PlayableAreaM2 == nil {
		return nil, rpc.Errorf(rpc.InvalidArgument, "playable_area_m2 est absent")
	}
	// La surface est ramenée en simple précision, celle de Game.Core, avant tout contrôle.
	area := float32(*input.PlayableAreaM2)
	if !(area > 0) || math.IsInf(float64(area), 0) {
		return nil, rpc.Errorf(rpc.InvalidArgument, "playable_area_m2 doit être un nombre fini strictement positif")
	}
	if input.DeviceTier != "A" && input.DeviceTier != "B" && input.DeviceTier != "C" {
		return nil, rpc.Errorf(rpc.InvalidArgument, "device_tier doit valoir A, B ou C")
	}
	// L'entrée est valide : la suite ne dépend plus de la connexion du client.
	ctx, cancel := detach(ctx)
	defer cancel()
	// Sans cellule (localisation refusée) : menace par défaut, aucune cellule enregistrée.
	threatLevel := s.Balance.Spawn.Threat.DefaultWithoutLocation
	if input.Cell != "" {
		level, _, err := s.Cells.Threat(ctx, input.Cell)
		if err != nil {
			return nil, err
		}
		threatLevel = level
	}
	stored, err := s.Profiles.Load(ctx, userID)
	if err != nil {
		return nil, err
	}
	seed, err := newSeed(s.Entropy)
	if err != nil {
		return nil, err
	}
	id, err := newID(s.Entropy)
	if err != nil {
		return nil, err
	}
	now := s.Now().UTC().Truncate(time.Microsecond) // précision de TIMESTAMPTZ
	limits := s.Balance.Progression.Plausibility
	level := s.Table.Level(stored.XP)
	// Rencontres créditées dans le profil dont la fermeture est restée en suspens : elles
	// ne sont pas abandonnées, Issue finit de les fermer.
	credited := map[string][]byte{}
	for _, settlement := range stored.Settled {
		if len(settlement.Result) > 0 {
			credited[settlement.EncounterID] = settlement.Result
		}
	}
	var record Record
	// Une rencontre délivrée qui n'est pas complétée termine la série, comme une mort :
	// si Issue en abandonne une, la nouvelle repart du premier groupe.
	build := func(abandoned bool) (Record, error) {
		groups := stored.Streak.Groups
		if abandoned {
			groups = 0
		}
		group, err := spawn.Generate(s.Balance, seed, area, threatLevel, level, groups, soloPlayers, s.Table.UnlockedWeapons(level))
		record = Record{
			ID: id, UserID: userID, Cell: input.Cell, Seed: seed, Wave: groups + 1,
			Composition: Composition{Robots: group.Robots, Pickups: group.Pickups},
			IssuedAt:    now, ExpiresAt: now.Add(time.Duration(limits.EncounterTTLMinutes) * time.Minute),
			Status: StatusIssued,
		}
		return record, err
	}
	issued, abandoned, err := s.Store.Issue(ctx, userID, now.Add(-requestWindow), limits.MaxRequestsPerHour, credited, build)
	if err != nil {
		return nil, fmt.Errorf("encounter: enregistrement : %w", err)
	}
	if !issued {
		return nil, rpc.Errorf(rpc.RateLimited, "plus de %d demandes de rencontre dans l'heure", limits.MaxRequestsPerHour)
	}
	if len(abandoned) > 0 {
		// La série retombe dans le profil. Si un crédit a croisé l'abandon, c'est lui qui
		// vaut : la rencontre est rendue à l'état « completed ».
		late, err := s.forfeit(ctx, userID, abandoned, false)
		if err != nil {
			return nil, err
		}
		for lateID, result := range late {
			if _, err := s.Store.Close(ctx, lateID, StatusCompleted, result); err != nil {
				s.Warn("rencontre %s créditée puis abandonnée, fermeture en attente : %v", lateID, err)
			}
		}
	}
	return Issued{
		EncounterID: id, Seed: seed, ThreatLevel: threatLevel, Wave: record.Wave,
		Robots: record.Composition.Robots, Pickups: record.Composition.Pickups, ExpiresAt: record.ExpiresAt.Format(time.RFC3339),
	}, nil
}
