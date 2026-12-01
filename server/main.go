// Module JETABLE de la branche de vérification devops/3-verif : ne jamais fusionner.
package main

import (
	"context"
	"database/sql"
	"strings"

	"github.com/heroiclabs/nakama-common/runtime"
)

// banner construit le message de démarrage.
func banner(name string) string {
	name = strings.TrimSpace(name)
	if name == "" {
		name = "unbot"
	}
	parts := []string{"module", name, "chargé"}
	return strings.Join(parts, " ")
}

// InitModule est le point d'entrée appelé par Nakama.
func InitModule(_ context.Context, logger runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, _ runtime.Initializer) error {
	logger.Info(banner("verif"))
	return nil
}
