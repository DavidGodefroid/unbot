// Module Go Nakama d'Unbot (docs/spec.md, section 6). Se construit en greffon dans
// heroiclabs/nakama-pluginbuilder, à la version figée par docs/versions.md :
//
//	go build -trimpath -buildmode=plugin -o unbot.so .
package main

import (
	"context"
	"database/sql"

	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/module"
)

// InitModule est le point d'entrée appelé par Nakama au chargement du greffon.
func InitModule(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, initializer runtime.Initializer) error {
	if err := module.Init(ctx, logger, db, nk, initializer, module.Getenv(ctx)); err != nil {
		return err
	}
	// Ni les données des autres joueurs, ni les API standard que le jeu n'utilise pas.
	return module.RegisterDenied(initializer)
}

func main() {}
