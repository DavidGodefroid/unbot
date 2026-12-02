package squad

import (
	"sync/atomic"
	"testing"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// applyFrame rejoue les robots d'une trame sur view, comme un client.
func applyFrame(t *testing.T, view map[uint32]*matchpb.CompactRobotPose, f *matchpb.ServerFrame) {
	t.Helper()
	for _, pose := range f.GetRobots().GetRobots() {
		view[pose.GetRobotId()] = proto.CloneOf(pose)
	}
	for _, delta := range f.GetRobots().GetDeltas() {
		base := view[delta.GetRobotId()]
		if base == nil {
			t.Fatalf("variation du robot %d sans base", delta.GetRobotId())
		}
		view[delta.GetRobotId()] = applyRobotDelta(base, delta)
	}
}

// Issue #20 : au pas où le dernier robot tombe, chaque destinataire reçoit la trame de ce
// pas (dernier KillConfirmed, dernières variations de l'hôte, état DESTROYED de chaque
// robot) AVANT le WaveState d'entracte.
func TestLastKillFrameBeforeIntermission(t *testing.T) {
	h := combat(t)
	ids := sortedKeys(h.s.robots)
	last := ids[len(ids)-1]
	pose := func(aim uint32) *matchpb.CompactRobotPose {
		return &matchpb.CompactRobotPose{RobotId: last, Position: &matchpb.CompactVec3{ZCm: 500}, State: matchpb.RobotState_AIMING, AimProgress: aim}
	}
	h.send("host", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{Tick: 1, Robots: []*matchpb.CompactRobotPose{pose(0)}})
	// Tous les robots en poses absolues : p2 et p3 reviennent.
	for _, id := range []string{"p2", "p3"} {
		h.s.Disconnect(id, h.now)
		h.s.Connect(id, h.now)
	}
	views := map[string]map[uint32]*matchpb.CompactRobotPose{"p2": {}, "p3": {}}
	for _, id := range ids[:len(ids)-1] {
		for tries := 0; !h.s.robots[id].destroyed; tries++ {
			if tries > 40 {
				t.Fatalf("robot %d jamais détruit", id)
			}
			h.shoot("host", id)
			h.advance(400 * time.Millisecond)
		}
	}
	out := h.drain()
	for user, view := range views {
		for _, f := range frames(h, user, out) {
			applyFrame(t, view, f)
		}
	}
	// Dernier robot : à chaque pas, l'hôte le fait viser un peu plus, puis un joueur tire.
	for aim := uint32(1); h.s.Phase() == matchpb.MatchPhase_ENCOUNTER; aim++ {
		if aim > 60 {
			t.Fatalf("dernier robot jamais détruit")
		}
		h.send("host", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{Tick: 1 + aim, Deltas: []*matchpb.RobotDelta{{RobotId: last, AimProgress: ptr(aim)}}})
		h.shoot("host", last)
		h.advance(time.Second / TickRate)
		out = h.drain()
		for user, view := range views {
			wave, killed := -1, false
			for k, o := range out {
				if o.To != nil && !contains(o.To, user) || o.Except == user {
					continue
				}
				switch o.Op {
				case matchpb.OpCode_OP_CODE_WAVE_STATE:
					if wave < 0 {
						wave = k
					}
				case matchpb.OpCode_OP_CODE_SERVER_FRAME:
					f := &matchpb.ServerFrame{}
					if err := proto.Unmarshal(o.Data, f); err != nil {
						t.Fatal(err)
					}
					if wave >= 0 {
						t.Fatalf("%s : trame du pas après le WaveState : %v", user, f)
					}
					applyFrame(t, view, f)
					for _, kill := range f.GetKills() {
						killed = killed || kill.GetRobotId() == last
					}
				}
			}
			if h.s.Phase() != matchpb.MatchPhase_INTERMISSION {
				continue
			}
			if wave < 0 || !killed {
				t.Fatalf("%s : WaveState d'entracte %d, dernier KillConfirmed %v : %v", user, wave, killed, out)
			}
			for _, id := range ids {
				want := proto.CloneOf(h.s.robots[id].pose)
				if id == last {
					want = pose(aim)
					want.State = matchpb.RobotState_DESTROYED
				}
				if !proto.Equal(view[id], want) || want.GetState() != matchpb.RobotState_DESTROYED {
					t.Errorf("%s : robot %d reconstruit %v avant l'entracte, attendu %v", user, id, view[id], want)
				}
			}
		}
	}
}

// ADR 0014, point 2 : chaque WaveState porte le niveau de menace avec lequel le groupe a
// été tiré (combat, reprise, entracte) ; avant le tirage, la menace connue de la cellule.
func TestWaveStateThreatLevel(t *testing.T) {
	h := newHarness(t)
	var level atomic.Int64
	level.Store(3)
	h.s.deps.Threat = func(string) int { return int(level.Load()) }
	h.s.Connect("host", h.now)
	if w := find(h, matchpb.OpCode_OP_CODE_WAVE_STATE, "host", h.drain(), waveFactory); len(w) != 1 || w[0].ThreatLevel != 2 {
		t.Errorf("entrée en LOBBY : %v, niveau 2 (lu à la création) attendu", w)
	}
	h.join("p2", "p3")
	h.advance(time.Second)
	for deadline := time.Now().Add(5 * time.Second); h.s.threat.Load() != 3; time.Sleep(time.Millisecond) {
		if time.Now().After(deadline) {
			t.Fatal("menace jamais relue au scan")
		}
	}
	h.drain()
	h.startWave("host")
	h.s.threat.Store(5) // la menace change : le groupe en cours reste tiré au niveau 3
	h.s.Disconnect("p3", h.now)
	h.s.Connect("p3", h.now)
	h.stand("host", 0, 0)
	out := h.drain()
	h.killAll("host")
	h.advance(time.Second)
	out = append(out, h.drain()...)
	phases := map[matchpb.MatchPhase]int{}
	for _, user := range []string{"host", "p2", "p3"} {
		for _, w := range find(h, matchpb.OpCode_OP_CODE_WAVE_STATE, user, out, waveFactory) {
			phases[w.Phase]++
			if w.ThreatLevel != 3 {
				t.Errorf("%s : WaveState %v au niveau %d, tiré au niveau 3", user, w.Phase, w.ThreatLevel)
			}
		}
	}
	// Tirage annoncé à trois joueurs, plus la reprise de p3 ; entracte annoncé à trois.
	if phases[matchpb.MatchPhase_ENCOUNTER] != 4 || phases[matchpb.MatchPhase_INTERMISSION] != 3 {
		t.Errorf("WaveState par phase : %v", phases)
	}
}

func waveFactory() *matchpb.WaveState { return &matchpb.WaveState{} }
