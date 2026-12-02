//go:build integration

package itest

import (
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/threat"
)

// ADR 0014, point 2 : chaque WaveState (entrée, tirage, reprise, entracte) porte le niveau
// de menace de la cellule avec lequel le serveur a tiré le groupe, celui que
// rpc_enter_cell rend pour la même période.
func TestSquadThreatLevelEndToEnd(t *testing.T) {
	t.Parallel()
	// Une seule période de menace pour tout le test (moins d'une minute).
	if end := threat.PeriodStart(time.Now(), period).Add(period); time.Until(end) < time.Minute {
		time.Sleep(time.Until(end) + time.Second)
	}
	matchID, players := openSquad(t, "menace")
	want, ok := call(t, players[0].session, "rpc_enter_cell", `{"cell":"`+sampleCell+`"}`)["threat_level"].(float64)
	if !ok || want < 1 || want > 5 {
		t.Fatalf("rpc_enter_cell : menace %v", want)
	}
	spawns := startEncounter(t, matchID, players[0])
	// Reprise : le joueur 3 revient pendant le groupe et reçoit l'état du match.
	p := players[3]
	p.rt.Close()
	rt, err := nakama.Connect(p.session)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(rt.Close)
	if p.rt = rt; rt.Join(matchID) != nil {
		t.Fatal("reconnexion refusée")
	}
	await(t, "WaveState de reprise", func() bool { return lastWave(t, p, matchpb.MatchPhase_ENCOUNTER) != nil })
	p.send(t, matchID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Position: p.pos})
	for i, spawn := range spawns {
		destroy(t, matchID, players[i%len(players)], spawn)
	}
	for i, p := range players {
		await(t, "entracte", func() bool { return lastWave(t, p, matchpb.MatchPhase_INTERMISSION) != nil })
		phases := map[matchpb.MatchPhase]bool{}
		for _, w := range waves(t, p) {
			phases[w.Phase] = true
			if float64(w.ThreatLevel) != want {
				t.Errorf("joueur %d : WaveState %v (groupe %d) au niveau %d, menace de la cellule %v", i, w.Phase, w.Wave, w.ThreatLevel, want)
			}
		}
		if !phases[matchpb.MatchPhase_ENCOUNTER] || !phases[matchpb.MatchPhase_INTERMISSION] {
			t.Errorf("joueur %d : phases reçues %v", i, phases)
		}
	}
}
