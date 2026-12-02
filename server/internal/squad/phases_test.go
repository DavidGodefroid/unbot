package squad

import (
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// ADR 0008, point 4 : un robot que l'hôte n'a pas placé 10 s après l'entrée en ENCOUNTER
// est retiré ; le groupe se termine quand les robots placés sont détruits ; le WaveState ne
// le liste plus et le règlement ne le compte pas.
func TestUnplacedRobotIsWithdrawnAfterTenSeconds(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.join("p2")
	h.advance(time.Second)
	h.send("host", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 30})
	ids := sortedKeys(h.s.robots)
	missing := ids[len(ids)-1]
	report := &matchpb.PlacementReport{}
	for _, id := range ids[:len(ids)-1] {
		report.Robots = append(report.Robots, &matchpb.RobotPlacement{RobotId: id, Position: vec(0, 0, 5)})
	}
	h.send("host", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, report)
	h.drain()
	h.advance(9900 * time.Millisecond)
	if h.s.robots[missing] == nil || len(waveStates(h, h.drain())) != 0 {
		t.Fatal("robot retiré avant 10 s")
	}
	h.advance(200 * time.Millisecond)
	states := waveStates(h, h.drain())
	if h.s.robots[missing] != nil || len(states) != 1 || len(states[0].Spawns) != len(ids)-1 {
		t.Fatalf("après 10 s : robot %d présent %v, WaveState %v", missing, h.s.robots[missing] != nil, states)
	}
	for _, spawn := range states[0].Spawns {
		if spawn.RobotId == missing {
			t.Errorf("WaveState liste encore le robot retiré")
		}
	}
	h.stand("host", 0, 0)
	h.killAll("host")
	h.advance(100 * time.Millisecond)
	if h.s.Phase() != matchpb.MatchPhase_INTERMISSION || len(h.settled) != 1 || !h.settled[0].Destroyed || len(h.settled[0].Composition.Robots) != len(ids)-1 {
		t.Fatalf("fin du groupe sans le robot retiré : %v, %+v", h, h.settled)
	}
}

// ADR 0008, point 4 : sans PlacementReport de l'hôte 20 s après l'entrée en SCANNING,
// l'hôte passe au membre connecté suivant, puis au suivant, en boucle.
func TestSilentHostIsReplacedAfterTwentySeconds(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.join("p2", "p3")
	h.advance(100 * time.Millisecond)
	h.s.Disconnect("p3", h.now)
	h.drain()
	migrations := func() []string {
		var to []string
		for _, m := range find(h, matchpb.OpCode_OP_CODE_HOST_MIGRATION, "", h.drain(), func() *matchpb.HostMigration { return &matchpb.HostMigration{} }) {
			to = append(to, h.s.userAt(m.NewHostSeat))
		}
		return to
	}
	h.advance(19900 * time.Millisecond)
	if got := migrations(); len(got) != 0 || h.s.Host() != "host" {
		t.Fatalf("avant 20 s : %v", got)
	}
	h.advance(200 * time.Millisecond)
	if got := migrations(); len(got) != 1 || got[0] != "p2" {
		t.Fatalf("après 20 s : %v", got)
	}
	h.advance(20 * time.Second) // p3 déconnecté : retour à l'hôte d'origine
	if got := migrations(); len(got) != 1 || got[0] != "host" {
		t.Fatalf("après 40 s : %v", got)
	}
	h.send("host", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 30})
	h.advance(9 * time.Second)
	if got := migrations(); h.s.Phase() != matchpb.MatchPhase_ENCOUNTER || len(got) != 0 {
		t.Errorf("en combat, pas de migration : %v, %v", h, got)
	}
	// Aucun robot placé : tous retirés à 10 s, le groupe se termine sans être détruit.
	h.advance(1100 * time.Millisecond)
	if h.s.Phase() != matchpb.MatchPhase_INTERMISSION || len(h.settled) != 1 || h.settled[0].Destroyed {
		t.Errorf("groupe sans robot placé : %v, %+v", h, h.settled)
	}
}
