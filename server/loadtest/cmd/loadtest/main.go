// Commande loadtest : joueurs simulés contre Nakama (procédure : server/loadtest/README.md).
//
//	cd server && go run ./loadtest/cmd/loadtest -players 1000 -ramp 2m -duration 10m \
//	  -containers nakama=unbot-nakama-1,postgres=unbot-postgres-1 -out rapport
package main

import (
	"os"

	"github.com/davidgodefroid/unbot/server/loadtest"
)

func main() {
	os.Exit(loadtest.Main(os.Args[1:], os.Getenv, os.Stdout, os.Stderr))
}
