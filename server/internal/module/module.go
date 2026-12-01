package module

import (
	"context"
	"database/sql"
	"fmt"
	"os"
	"time"

	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/cell"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/progression"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// codeInternal est le code gRPC « Internal » (HTTP 500) rendu pour une panne interne,
// seul cas où un RPC d'Unbot répond par une erreur Nakama plutôt que par un corps JSON.
const codeInternal = 13

// purgeInterval espace les purges de cell_state : une au démarrage, puis une par jour.
const purgeInterval = 24 * time.Hour

// RPCFunc est la signature d'un RPC Nakama (runtime.Initializer.RegisterRpc).
type RPCFunc = func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, payload string) (string, error)

// Registrar est la partie de runtime.Initializer dont le module a besoin.
type Registrar interface {
	RegisterRpc(id string, fn RPCFunc) error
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
	unlockLevels := make(map[string]int, len(cfg.Weapons.Weapons))
	for name, weapon := range cfg.Weapons.Weapons {
		unlockLevels[name] = weapon.UnlockLevel
	}
	profiles := &profile.Service{
		Store: profileStore{nk}, Accounts: accounts{nk},
		Table: progression.New(cfg.Progression.XPPerLevelFactor, cfg.Progression.MaxLevel, unlockLevels),
	}
	cells := &cell.Service{
		Store: cell.SQLStore{DB: db}, Now: time.Now,
		Config: cell.Config{
			MinThreat: cfg.Spawn.Threat.Min, MaxThreat: cfg.Spawn.Threat.Max,
			Period:              time.Duration(cfg.Spawn.Threat.PeriodMinutes) * time.Minute,
			KillsBonusThreshold: cfg.Spawn.Threat.KillsBonusThreshold,
			H3Resolution:        cfg.Spawn.Cell.H3Resolution,
			Retention:           time.Duration(cfg.Progression.Plausibility.CellStateRetentionDays) * 24 * time.Hour,
		},
	}
	handlers := []struct {
		id      string
		handler rpc.Handler
	}{
		{"rpc_get_profile", profiles.HandleGetProfile},
		{"rpc_enter_cell", cells.HandleEnterCell},
	}
	for _, h := range handlers {
		if err := reg.RegisterRpc(h.id, wrap(h.id, h.handler)); err != nil {
			return fmt.Errorf("module: enregistrement de %s : %w", h.id, err)
		}
	}
	go every(ctx, purgeInterval, func() {
		if purged, err := cells.Purge(ctx); err != nil {
			logger.Error("purge de cell_state : %v", err)
		} else {
			logger.Info("purge de cell_state : %d ligne(s) supprimée(s)", purged)
		}
	})
	logger.Info("module Unbot chargé : API %s, réglages lus dans %s, %d RPC", rpc.APIVersion, dir, len(handlers))
	return nil
}

// wrap adapte un handler à Nakama : joueur lu dans le contexte, enveloppe commune, et
// panne interne journalisée sans détail pour le client.
func wrap(id string, handler rpc.Handler) RPCFunc {
	return func(ctx context.Context, logger runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, payload string) (string, error) {
		userID, _ := ctx.Value(runtime.RUNTIME_CTX_USER_ID).(string)
		body, err := rpc.Call(ctx, handler, userID, payload)
		if err != nil {
			logger.Error("%s : panne interne : %v", id, err)
			return "", runtime.NewError("internal error", codeInternal)
		}
		return body, nil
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
