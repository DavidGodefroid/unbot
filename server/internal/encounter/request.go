package encounter

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"math"
	"slices"
	"sync"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/cell"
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

// settleTimeout borne le travail d'un RPC une fois son entrée validée. Ce travail ne
// suit plus la connexion du client (voir detach) : il lui faut son propre délai.
//
// Nakama 3.42.0 ne rend pas la réponse d'un RPC qui a duré plus de 10 s
// (socket.write_timeout_ms par défaut, gardé par docker-compose.yml) : la connexion est
// fermée sans réponse. Mesuré par TestNakamaDropsAnAnswerLaterThanTenSeconds : réponse
// reçue après 9 s, perdue après 11,5 s. Le délai reste donc en dessous, attente des
// projections comprise (projectWait) : une transaction qui n'a pas abouti à ce terme est
// annulée et le client reçoit une panne, plutôt qu'un règlement validé derrière une
// réponse qu'il ne recevra pas.
const settleTimeout = 7 * time.Second

// requestAttempts borne les reprises d'une demande dont la transaction a croisé celle
// d'une autre demande du même joueur (voir HandleRequestEncounter).
const requestAttempts = 3

// detach rend un contexte qui garde les valeurs de ctx mais pas son annulation : Nakama
// annule le contexte d'un RPC quand le client coupe la connexion, et la transaction en
// cours serait annulée avec lui. Elle va à son terme, que le client l'attende ou non.
func detach(ctx context.Context) (context.Context, context.CancelFunc) {
	return context.WithTimeout(context.WithoutCancel(ctx), settleTimeout)
}

// Cells est la partie de cell.Service dont les rencontres ont besoin.
type Cells interface {
	Threat(ctx context.Context, cell string) (level int, periodEnd time.Time, err error)
	ThreatAt(ctx context.Context, cell string, at time.Time) (level int, err error)
	RecordKillsIn(ctx context.Context, store cell.Store, cell string, kills int, killedAt time.Time) error
}

// Boards écrit les classements Nakama.
type Boards interface {
	// Write fait valoir score à la ligne du joueur dans le classement kind
	// (leaderboard.Weekly ou leaderboard.BestStreak), pour la période en cours ; un score
	// nul retire la ligne. Deux écritures du même score laissent le même classement.
	Write(ctx context.Context, kind, userID string, score int64) error
}

// Mirror recopie l'état d'un joueur dans son objet de profil (profile.Service).
type Mirror interface {
	WriteProfile(ctx context.Context, state *profile.State) error
}

// Service délivre et termine les rencontres en solo.
type Service struct {
	Store  Store
	Cells  Cells
	Boards Boards
	Mirror Mirror
	// Accounts lit le compte Nakama du joueur, pour l'export de ses données.
	Accounts Accounts
	Balance  *balance.Config
	Table    *progression.Table
	Rules    score.Rules
	// Now est l'horloge du serveur ; Entropy une source cryptographique (crypto/rand.Reader).
	Now     func() time.Time
	Entropy io.Reader
	// Warn journalise ce qui demande l'attention de l'exploitant : compte exclu des
	// classements, projection en échec.
	Warn func(format string, args ...any)

	slotsOnce sync.Once
	slots     chan struct{}
}

// requestInput est l'entrée de rpc_request_encounter.
type requestInput struct {
	Cell           string   `json:"cell"`
	PlayableAreaM2 *float64 `json:"playable_area_m2"`
	DeviceTier     string   `json:"device_tier"`
	// StreakEnded est lu brut : seul un booléen JSON est admis (ADR 0006).
	StreakEnded json.RawMessage `json:"streak_ended"`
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

// errRetry annule une transaction de demande qui doit repartir du début.
var errRetry = errors.New("encounter: demande à reprendre")

// errAccountGone est la réponse du contrat à un appel pour un compte supprimé, que Nakama
// a laissé passer (voir Tx) : pas de session valide.
func errAccountGone() *rpc.Error { return rpc.Errorf(rpc.Unauthenticated, "compte supprimé") }

// HandleRequestEncounter est le handler de rpc_request_encounter.
//
// La demande est idempotente. Un joueur n'a qu'une rencontre en cours : s'il en a une
// « issued » qui n'est pas échue, elle lui est redélivrée telle quelle (même identifiant,
// même graine, même composition, même échéance), quelle que soit l'entrée de ce nouvel
// appel, sans rien abandonner et sans compter dans la limite horaire. Un client dont la
// réponse s'est perdue redemande donc sans conséquence : ni sa série ni ses armes prêtées
// ne bougent. Une nouvelle rencontre n'est créée que s'il n'en a aucune en cours ; une
// rencontre en cours mais échue est un abandon, qui termine la série avant d'en créer une.
//
// « streak_ended » (ADR 0006, ADR 0007) : le client déclare une mort que le serveur n'a pas
// vue, dans un groupe joué hors connexion. La série se termine dans la transaction de la
// demande (série, groupes et armes prêtées à zéro ; record et expérience gardés), que la
// rencontre soit nouvelle ou redélivrée :
//
//   - nouvelle : composée après la fin de série, elle repart en vague 1 ;
//   - redélivrée : elle garde tous ses champs (identifiant, graine, composition, vague,
//     échéance), mais sa complétion est créditée dans la nouvelle série. Sa vague reste
//     celle de l'émission, même si la série repart de zéro : après sa complétion, la série
//     vaut ses seuls robots et points (multiplicateur 1 au premier robot), un groupe détruit
//     s'il l'est en entier, et la demande suivante est en vague 2. best_streak ne prend que
//     le plus grand de l'ancien record et de la nouvelle série : l'ancienne série n'y
//     ajoute rien.
//
// Renvoyer le champ alors que la série est déjà à zéro ne change rien (réponse perdue).
// Sans le champ, une redélivrance ne touche pas à la série.
//
// Tout se fait dans une transaction, dans l'ordre des verrous du paquet :
//
//  0. le compte du joueur est verrouillé en partage : s'il a été supprimé, rien n'est
//     écrit et la réponse est UNAUTHENTICATED ; sinon sa suppression attend la fin de
//     la transaction, et le nettoyage qui la suit efface ce qu'elle a écrit ;
//  1. la rencontre « issued » du joueur est verrouillée. Si une complétion est en train
//     de la régler, la demande attend sa validation et voit son effet : wave, série ;
//  2. l'état du joueur est verrouillé (créé au premier appel) : deux demandes simultanées
//     passent l'une après l'autre ;
//  3. la seconde relit la rencontre en cours : celle que la première vient de créer lui
//     est redélivrée. Deux demandes simultanées rendent donc la même rencontre ;
//  4. limite horaire (rencontres créées dans l'heure, lues dans encounters), composition,
//     insertion. Si l'index unique refuse l'insertion (le joueur a déjà une rencontre
//     « issued », apparue sans passer par ces verrous), la demande repart du début et la
//     redélivre : ce n'est jamais une panne.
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
	if !slices.Contains([]string{"A", "B", "C", TierUnranked}, input.DeviceTier) {
		return nil, rpc.Errorf(rpc.InvalidArgument, "device_tier doit valoir A, B, C ou D")
	}
	streakEnded := false
	switch string(input.StreakEnded) {
	case "", "false":
	case "true":
		streakEnded = true
	default:
		return nil, rpc.Errorf(rpc.InvalidArgument, "streak_ended doit être un booléen")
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
	var record Record
	var redelivered, limited, changed, gone bool
	issue := func(tx Tx) error {
		redelivered, limited, changed = false, false, false
		exists, err := tx.Account(userID)
		if err != nil {
			return fmt.Errorf("compte : %w", err)
		}
		if gone = !exists; gone {
			return nil
		}
		current, found, err := tx.Issued(userID, true)
		if err != nil {
			return fmt.Errorf("rencontre en cours : %w", err)
		}
		state, created, err := tx.Player(userID)
		if err != nil {
			return fmt.Errorf("état du joueur : %w", err)
		}
		changed = created
		if !found {
			// Une autre demande a pu en créer une pendant l'attente du verrou du joueur.
			if current, found, err = tx.Issued(userID, false); err != nil {
				return fmt.Errorf("rencontre en cours : %w", err)
			}
			if found && now.After(current.ExpiresAt) {
				return errRetry // échue et pas verrouillée : repartir du début, dans l'ordre
			}
		}
		switch {
		case found && !now.After(current.ExpiresAt):
			record, redelivered = current, true
		case found:
			// Échue sans avoir été complétée : abandon, la série se termine.
			state.EndStreak()
			if err := tx.Close(current.ID, StatusExpired, nil, now, 0); err != nil {
				return fmt.Errorf("expiration de %s : %w", current.ID, err)
			}
			if err := tx.SavePlayer(state); err != nil {
				return fmt.Errorf("état du joueur : %w", err)
			}
			changed = true
		}
		if streakEnded && (state.Streak != (score.Streak{}) || len(state.LoanedWeapons) > 0) {
			// Mort hors connexion déclarée par le client (ADR 0006, ADR 0007) : la série se
			// termine comme pour une mort, que la rencontre soit redélivrée ou à composer
			// (elle repart alors en vague 1). Le record et l'expérience restent.
			state.EndStreak()
			if err := tx.SavePlayer(state); err != nil {
				return fmt.Errorf("état du joueur : %w", err)
			}
			changed = true
		}
		if changed {
			if err := tx.Enqueue(userID, KindProfile); err != nil {
				return fmt.Errorf("file des projections : %w", err)
			}
		}
		if redelivered {
			return nil
		}
		count, err := tx.IssuedSince(userID, now.Add(-requestWindow))
		if err != nil {
			return fmt.Errorf("compte des demandes : %w", err)
		}
		if limited = count >= limits.MaxRequestsPerHour; limited {
			return nil
		}
		level := s.Table.Level(state.XP)
		group, err := spawn.Generate(s.Balance, seed, area, threatLevel, level, state.Streak.Groups, soloPlayers, s.Table.UnlockedWeapons(level))
		if err != nil {
			return err
		}
		record = Record{
			ID: id, UserID: userID, Cell: input.Cell, Seed: seed, Wave: state.Streak.Groups + 1,
			Composition: Composition{Robots: group.Robots, Pickups: group.Pickups},
			IssuedAt:    now, ExpiresAt: now.Add(time.Duration(limits.EncounterTTLMinutes) * time.Minute),
			Status: StatusIssued, DeviceTier: input.DeviceTier,
		}
		if err := tx.Insert(record); errors.Is(err, ErrOpenEncounter) {
			// Une rencontre « issued » du joueur est apparue hors de l'ordre des verrous
			// (index unique) : repartir du début, où elle sera relue et redélivrée.
			return errRetry
		} else if err != nil {
			return fmt.Errorf("insertion : %w", err)
		}
		return nil
	}
	for attempt := 1; ; attempt++ {
		if err = s.Store.Tx(ctx, issue); !errors.Is(err, errRetry) || attempt == requestAttempts {
			break
		}
	}
	if err != nil {
		return nil, fmt.Errorf("encounter: demande : %w", err)
	}
	if gone {
		return nil, errAccountGone()
	}
	if changed {
		s.project(ctx, userID)
	}
	if limited {
		return nil, rpc.Errorf(rpc.RateLimited, "plus de %d demandes de rencontre dans l'heure", limits.MaxRequestsPerHour)
	}
	if redelivered {
		// La menace n'est pas gardée avec la rencontre : c'est celle de sa cellule à
		// l'instant de l'émission, relue dans cell_state.
		threatLevel = s.Balance.Spawn.Threat.DefaultWithoutLocation
		if record.Cell != "" {
			if threatLevel, err = s.Cells.ThreatAt(ctx, record.Cell, record.IssuedAt); err != nil {
				return nil, err
			}
		}
	}
	return Issued{
		EncounterID: record.ID, Seed: record.Seed, ThreatLevel: threatLevel, Wave: record.Wave,
		Robots: record.Composition.Robots, Pickups: record.Composition.Pickups, ExpiresAt: record.ExpiresAt.UTC().Format(time.RFC3339),
	}, nil
}

// LoadState implémente profile.States : l'état du joueur, créé au premier appel, avec
// sa copie dans le stockage Nakama. Compte supprimé : rien n'est créé, UNAUTHENTICATED.
func (s *Service) LoadState(ctx context.Context, userID string) (*profile.State, error) {
	var state *profile.State
	var created, gone bool
	err := s.Store.Tx(ctx, func(tx Tx) error {
		exists, err := tx.Account(userID)
		if gone = !exists; err != nil || gone {
			return err
		}
		if state, created, err = tx.Player(userID); err != nil || !created {
			return err
		}
		return tx.Enqueue(userID, KindProfile)
	})
	if err != nil {
		return nil, fmt.Errorf("encounter: état du joueur : %w", err)
	}
	if gone {
		return nil, errAccountGone()
	}
	if created {
		s.project(ctx, userID)
	}
	return state, nil
}
