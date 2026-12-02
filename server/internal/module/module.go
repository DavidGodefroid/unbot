package module

import (
	"context"
	"crypto/rand"
	"database/sql"
	"encoding/binary"
	"errors"
	"fmt"
	"os"
	"sync"
	"time"

	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/cell"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
	"github.com/davidgodefroid/unbot/server/internal/leaderboard"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/progression"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
	"github.com/davidgodefroid/unbot/server/internal/squad"
)

// codeInternal est le code gRPC « Internal » (HTTP 500) rendu pour une panne interne,
// seul cas où un RPC d'Unbot répond par une erreur Nakama plutôt que par un corps JSON.
const codeInternal = 13

// purgeInterval espace les purges de cell_state : une au démarrage, puis une toutes les dix
// minutes. Une ligne est donc supprimée au plus tard dix minutes après la fin de sa
// rétention (cell_state_retention_minutes, une heure : ADR 0013).
const purgeInterval = 10 * time.Minute

// sweepInterval espace les passes de rétention des rencontres (expiration, effacement des
// cellules) : une au démarrage, puis une toutes les dix minutes. La cellule d'une
// rencontre est donc effacée au plus tard 24 h et dix minutes après son émission.
const sweepInterval = 10 * time.Minute

// drainInterval espace le rattrapage des projections restées dans derived_pending
// (classements, copie du profil) : celles qu'un RPC n'a pas pu appliquer juste après sa
// transaction. La file est vide en temps normal, la passe ne coûte alors qu'une lecture.
const drainInterval = 15 * time.Second

// orphanInterval espace le nettoyage des données de joueurs sans compte : une passe au
// démarrage, puis une toutes les dix minutes. Une suppression faite par l'API client est
// suivie tout de suite par le hook d'après-suppression ; cette passe reprend les autres
// (console de Nakama, API serveur) et ce qu'un appel en vol aurait écrit juste après.
const orphanInterval = 10 * time.Minute

// taskTimeout borne une passe d'une tâche périodique : elle ne retient pas la suivante
// indéfiniment si la base ou Nakama ne répondent plus.
const taskTimeout = 5 * time.Minute

// codeCanceled est le code gRPC « Canceled » : le client a coupé avant la réponse.
const codeCanceled = 1

// MatchFactory est la signature d'une fabrique de match (runtime.Initializer.RegisterMatch).
type MatchFactory = func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule) (runtime.Match, error)

// RPCFunc est la signature d'un RPC Nakama (runtime.Initializer.RegisterRpc).
type RPCFunc = func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, payload string) (string, error)

// Registrar est la partie de runtime.Initializer dont le module a besoin.
type Registrar interface {
	AccountHooks
	AccountGuardHooks
	ProviderHooks
	RegisterRpc(id string, fn RPCFunc) error
	RegisterMatch(name string, fn MatchFactory) error
	RegisterShutdown(fn func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule)) error
}

// Getenv lit une variable dans l'environnement du runtime Nakama (--runtime.env), puis
// dans celui du processus.
func Getenv(ctx context.Context) func(string) string {
	env, _ := ctx.Value(runtime.RUNTIME_CTX_ENV).(map[string]string)
	return func(key string) string {
		if value := env[key]; value != "" {
			return value
		}
		return os.Getenv(key)
	}
}

// Init charge balance/, construit les services et enregistre les RPC. ctx est le contexte
// du serveur : la purge quotidienne de cell_state s'arrête avec lui.
func Init(ctx context.Context, logger runtime.Logger, db *sql.DB, nk Nakama, reg Registrar, getenv func(string) string) error {
	dir := balance.Dir(getenv)
	cfg, err := balance.Load(dir)
	if err != nil {
		return err
	}
	salt, err := threatSalt(getenv)
	if err != nil {
		return fmt.Errorf("module: sel de la menace : %w", err)
	}
	unlockLevels := make(map[string]int, len(cfg.Weapons.Weapons))
	for name, weapon := range cfg.Weapons.Weapons {
		unlockLevels[name] = weapon.UnlockLevel
	}
	table := progression.New(cfg.Progression.XPPerLevelFactor, cfg.Progression.MaxLevel, unlockLevels)
	warn := func(format string, args ...any) { logger.Warn(format, args...) }
	profiles := &profile.Service{Store: profileStore{nk}, Accounts: accounts{nk}, Table: table, Warn: warn}
	// Avant tout RPC : le pseudonyme affiché aux classements est filtré.
	if err := registerAccountGuards(reg, accounts{nk}); err != nil {
		return fmt.Errorf("module: filtre du compte : %w", err)
	}
	// Ni adresse, ni nom, ni photo des comptes Apple et Google (section 7).
	if err := registerProviderGuards(reg, db); err != nil {
		return fmt.Errorf("module: comptes Apple et Google : %w", err)
	}
	// Avant les RPC : une rencontre validée écrit dans les classements.
	if err := createLeaderboards(ctx, nk, cfg.Progression.Leaderboards.WeeklyResetCronUTC); err != nil {
		return fmt.Errorf("module: %w", err)
	}
	cells := &cell.Service{Store: cell.SQLStore{DB: db}, Now: time.Now, Config: cell.ConfigFrom(cfg, salt)}
	store := encounter.SQLStore{DB: db}
	encounters := &encounter.Service{
		Store: store, Cells: cells, Boards: boards{nk}, Mirror: profiles, Accounts: accounts{nk}, Warn: warn,
		Balance: cfg, Table: table, Rules: score.NewRules(cfg), Now: time.Now, Entropy: rand.Reader,
	}
	// L'état du joueur qui fait foi est en SQL (player_state), tenu par les rencontres.
	profiles.States = encounters
	squads := &squad.Service{Matches: nk, Resolution: cfg.Spawn.Cell.H3Resolution, LoadState: encounters.LoadState, Accounts: accounts{nk}}
	settling := &sync.WaitGroup{}
	if err := reg.RegisterMatch(squad.ModuleName, squad.NewMatch(squadDeps(ctx, logger, cfg, table, cells, encounters, squads.Forget, settling))); err != nil {
		return fmt.Errorf("module: enregistrement du match d'escouade : %w", err)
	}
	// À l'arrêt (shutdown_grace_sec > 0), les règlements en cours finissent avant la sortie.
	if err := reg.RegisterShutdown(func(ctx context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule) {
		awaitSettlements(ctx, settling)
	}); err != nil {
		return fmt.Errorf("module: arrêt du serveur : %w", err)
	}
	handlers := []struct {
		id      string
		handler rpc.Handler
	}{
		{"rpc_get_profile", profiles.HandleGetProfile},
		{"rpc_enter_cell", cells.HandleEnterCell},
		{"rpc_request_encounter", encounters.HandleRequestEncounter},
		{"rpc_complete_encounter", encounters.HandleCompleteEncounter},
		{"rpc_get_leaderboard", (&leaderboard.Service{Board: boards{nk}}).HandleGetLeaderboard},
		{"rpc_export_data", encounters.HandleExportData},
		{"rpc_create_squad", squads.HandleCreateSquad},
		{"rpc_join_squad", squads.HandleJoinSquad},
	}
	// Avant les RPC : la suppression d'un compte efface tout ce que le jeu garde du joueur.
	if err := registerAccountCleanup(reg, encounters); err != nil {
		return fmt.Errorf("module: nettoyage à la suppression d'un compte : %w", err)
	}
	for _, h := range handlers {
		if err := reg.RegisterRpc(h.id, wrap(h.id, guard(h.handler, store.AccountExists))); err != nil {
			return fmt.Errorf("module: enregistrement de %s : %w", h.id, err)
		}
	}
	go every(ctx, purgeInterval, func() {
		ctx, cancel := context.WithTimeout(ctx, taskTimeout)
		defer cancel()
		if purged, err := cells.Purge(ctx); err != nil {
			logger.Error("purge de cell_state : %v", err)
		} else if purged > 0 {
			logger.Info("purge de cell_state : %d ligne(s) supprimée(s)", purged)
		}
	})
	go every(ctx, sweepInterval, func() {
		ctx, cancel := context.WithTimeout(ctx, taskTimeout)
		defer cancel()
		expired, cleared, err := encounters.Sweep(ctx)
		if err != nil {
			logger.Error("rétention des rencontres : %v", err)
		}
		// ADR 0013, point 6 : au démarrage puis avec la rétention.
		if scrubbed, err := scrubAccounts(ctx, db); err != nil {
			logger.Error("comptes existants : adresse, photo et pseudonyme non nettoyés : %v", err)
		} else if scrubbed > 0 {
			logger.Info("comptes existants : %d compte(s) nettoyé(s)", scrubbed)
		}
		if expired > 0 || cleared > 0 {
			logger.Info("rétention des rencontres : %d expirée(s), %d cellule(s) effacée(s)", expired, cleared)
		}
	})
	go every(ctx, drainInterval, func() {
		ctx, cancel := context.WithTimeout(ctx, taskTimeout)
		defer cancel()
		if _, err := encounters.Drain(ctx); err != nil {
			logger.Error("rattrapage des projections : %v", err)
		}
	})
	go every(ctx, orphanInterval, func() {
		ctx, cancel := context.WithTimeout(ctx, taskTimeout)
		defer cancel()
		purged, err := encounters.PurgeOrphans(ctx)
		if err != nil {
			logger.Error("nettoyage des joueurs sans compte : %v", err)
		}
		if purged > 0 {
			logger.Info("nettoyage des joueurs sans compte : %d joueur(s) effacé(s)", purged)
		}
	})
	logger.Info("module Unbot chargé : API %s, réglages lus dans %s, %d RPC", rpc.APIVersion, dir, len(handlers))
	return nil
}

// wrap adapte un handler à Nakama : joueur lu dans le contexte, enveloppe commune, et
// panne interne journalisée sans détail pour le client. Un appel que le client a coupé
// avant la réponse (Nakama annule alors son contexte) n'est pas une panne : il est noté au
// niveau debug, sans l'erreur, dont le texte peut porter une cellule.
func wrap(id string, handler rpc.Handler) RPCFunc {
	return func(ctx context.Context, logger runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, payload string) (string, error) {
		userID, _ := ctx.Value(runtime.RUNTIME_CTX_USER_ID).(string)
		body, err := rpc.Call(ctx, handler, userID, payload)
		if err != nil && errors.Is(err, context.Canceled) && ctx.Err() != nil {
			logger.Debug("%s : appel annulé par le client avant la réponse", id)
			return "", runtime.NewError("canceled", codeCanceled)
		}
		if err != nil {
			logger.Error("%s : panne interne : %v", id, err)
			return "", runtime.NewError("internal error", codeInternal)
		}
		return body, nil
	}
}

// accountCheckTimeout borne la relecture du compte après une panne (voir guard).
const accountCheckTimeout = 2 * time.Second

// guard refuse les appels d'un compte supprimé : UNAUTHENTICATED, le handler n'est pas
// appelé. Nakama 3.42.0 accepte encore, jusqu'à son échéance, un jeton émis dans la même
// seconde que la suppression du compte (il note la révocation à la seconde et ne refuse
// que les jetons émis avant) : un client qui supprime son compte juste après s'être
// connecté garde une session valide.
//
// Ce contrôle d'entrée suffit aux RPC qui n'écrivent rien du joueur ; ceux qui écrivent
// refont le contrôle dans leur transaction, sous verrou (encounter.Tx.Account), seule
// garantie contre une suppression concurrente. Une panne survenue pendant l'appel est
// rendue UNAUTHENTICATED si le compte a disparu entre-temps (lecture du compte Nakama
// refusée, par exemple) : c'est la cause, pas une panne du serveur. Une lecture du compte
// en panne ne refuse rien : le handler décide, et ses écritures refont le contrôle.
func guard(handler rpc.Handler, exists func(ctx context.Context, userID string) (bool, error)) rpc.Handler {
	gone := func(ctx context.Context, userID string) bool {
		ok, err := exists(ctx, userID)
		return err == nil && !ok
	}
	return func(ctx context.Context, userID string, payload []byte) (any, error) {
		if gone(ctx, userID) {
			return nil, rpc.Errorf(rpc.Unauthenticated, "compte supprimé")
		}
		result, err := handler(ctx, userID, payload)
		var contract *rpc.Error
		if err != nil && !errors.As(err, &contract) {
			check, cancel := context.WithTimeout(context.WithoutCancel(ctx), accountCheckTimeout)
			defer cancel()
			if gone(check, userID) {
				return nil, rpc.Errorf(rpc.Unauthenticated, "compte supprimé pendant l'appel")
			}
		}
		return result, err
	}
}

// every lance task tout de suite, puis à chaque intervalle, jusqu'à la fin de ctx.
func every(ctx context.Context, interval time.Duration, task func()) {
	ticker := time.NewTicker(interval)
	defer ticker.Stop()
	for {
		task()
		select {
		case <-ctx.Done():
			return
		case <-ticker.C:
		}
	}
}

// squadTimeout borne la lecture de la menace d'une cellule pour un match (hors de sa
// boucle) ; settleSquadTimeout, le règlement d'un groupe, fait hors de la boucle.
const (
	squadTimeout       = 2 * time.Second
	settleSquadTimeout = 30 * time.Second
	settleSquadTries   = 3
)

// awaitSettlements attend la fin des règlements d'escouade en cours, au plus jusqu'à la
// fin de ctx (délai de grâce de Nakama).
func awaitSettlements(ctx context.Context, settling *sync.WaitGroup) {
	done := make(chan struct{})
	go func() { settling.Wait(); close(done) }()
	select {
	case <-done:
	case <-ctx.Done():
	}
}

// squadDeps relie le match d'escouade aux services du module.
func squadDeps(ctx context.Context, logger runtime.Logger, cfg *balance.Config, table *progression.Table,
	cells *cell.Service, encounters *encounter.Service, left func(matchID, userID string), settling *sync.WaitGroup,
) squad.Deps {
	return squad.Deps{
		Config: cfg, Table: table, Rules: score.NewRules(cfg),
		Threat: func(cellID string) int {
			if cellID == "" {
				return cfg.Spawn.Threat.DefaultWithoutLocation
			}
			ctx, cancel := context.WithTimeout(ctx, squadTimeout)
			defer cancel()
			level, _, err := cells.Threat(ctx, cellID)
			if err != nil {
				logger.Error("match d'escouade : menace de la cellule : %v", err)
				return cfg.Spawn.Threat.DefaultWithoutLocation
			}
			return level
		},
		Left: left,
		// Le règlement passe par la base : il ne retient pas la boucle du match. Rejouable,
		// il est retenté ; un échec persistant est journalisé. settling le compte, pour que
		// l'arrêt du serveur l'attende.
		Settle: func(wave encounter.SquadWave) <-chan struct{} {
			done := make(chan struct{})
			settling.Add(1)
			go func() {
				defer settling.Done()
				defer close(done)
				var err error
				for try := 1; try <= settleSquadTries; try++ {
					settle, cancel := context.WithTimeout(context.WithoutCancel(ctx), settleSquadTimeout)
					err = encounters.SettleSquad(settle, wave)
					cancel()
					if err == nil {
						return
					}
					time.Sleep(time.Duration(try) * time.Second)
				}
				logger.Error("match %s : règlement du groupe %d en échec : %v", wave.MatchID, wave.Wave, err)
			}()
			return done
		},
		Random: func() uint64 {
			var raw [8]byte
			_, _ = rand.Read(raw[:])
			return binary.BigEndian.Uint64(raw[:])
		},
		Warn: func(format string, args ...any) { logger.Warn(format, args...) },
	}
}
