//go:build integration

package itest

import (
	"fmt"
	"testing"
)

// N7 : « docker stop » au milieu d'un groupe règle le groupe en cours avant l'arrêt du
// serveur : le kill déjà marqué est crédité. Pas de t.Parallel : le serveur s'arrête.
func TestSquadSettledWhenServerStopsEndToEnd(t *testing.T) {
	matchID, players := openSquad(t, "server-stop")
	spawns := startEncounter(t, matchID, players[0])
	destroy(t, matchID, players[1], spawns[0])
	await(t, "kill confirmé", func() bool { return len(kills(t, players[2])) == 1 })
	err := nakama.Shutdown()
	if restart := nakama.Restart(); err == nil {
		err = restart
	}
	if err != nil {
		t.Fatal(err)
	}
	query := fmt.Sprintf(`SELECT count(*), COALESCE(sum((result->>'kills')::int), 0) FROM encounters
		WHERE match_id = '%s' AND status = 'completed'`, matchID)
	if got := sqlExec(t, query); got != "4|1" {
		t.Fatalf("règlement à l'arrêt du serveur : %s (lignes|kills), attendu 4|1", got)
	}
}
