package squad

import (
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

func frames(h *harness, userID string, out []Outgoing) []*matchpb.ServerFrame {
	return find(h, matchpb.OpCode_OP_CODE_SERVER_FRAME, userID, out, func() *matchpb.ServerFrame { return &matchpb.ServerFrame{} })
}

// ADR 0008, point 9 : un ServerFrame par joueur à 10 Hz, avec les PlayerState des autres
// (siège rempli) et les robots changés ; tout chaque seconde et après une entrée.
func TestServerFrameCadenceAndDeltas(t *testing.T) {
	h := combat(t)
	ids := sortedKeys(h.s.robots)
	h.advance(time.Second)
	h.drain()
	moving := ids[0]
	for i := 0; i < 10; i++ { // 1 s : l'hôte déplace un robot et vise p2 à chaque pas
		h.send("host", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{Tick: uint32(i), Robots: []*matchpb.CompactRobotPose{
			{RobotId: moving, Position: &matchpb.CompactVec3{XCm: int32(i), ZCm: 500}, State: matchpb.RobotState_AIMING, TargetSeat: 2, AimProgress: 128},
		}})
		h.stand("p2", 3, 0)
		h.advance(100 * time.Millisecond)
	}
	out := h.drain()
	got := frames(h, "p3", out)
	if len(got) != 10 || len(find(h, matchpb.OpCode_OP_CODE_PLAYER_STATE, "", out, func() *matchpb.PlayerState { return &matchpb.PlayerState{} })) != 0 {
		t.Fatalf("%d ServerFrame en 1 s, attendu 10, sans PlayerState relayé", len(got))
	}
	full := 0
	for _, f := range got {
		if f.Robots.GetFull() {
			full++
			if len(f.Robots.Robots) != len(ids) || len(f.Players) != 2 {
				t.Errorf("trame complète : %d robots, %d joueurs", len(f.Robots.Robots), len(f.Players))
			}
			continue
		}
		if len(f.Players) != 1 || f.Players[0].Seat != 2 || len(f.Robots.GetRobots()) != 1 || f.Robots.Robots[0].RobotId != moving || f.Robots.Tick == 0 {
			t.Errorf("trame de différences : %v", f)
		}
	}
	if full != 1 {
		t.Errorf("%d trames complètes en 1 s", full)
	}
	// Reconnexion : trame complète au premier pas de 10 Hz, pour ce seul joueur.
	h.s.Disconnect("p3", h.now)
	h.s.Connect("p3", h.now)
	if !h.s.members["p3"].needFull || h.s.members["p2"].needFull {
		t.Error("trame complète demandée pour le seul joueur reconnecté")
	}
	h.drain()
	h.advance(100 * time.Millisecond)
	if f := frames(h, "p3", h.drain()); len(f) != 1 || !f[0].Robots.GetFull() || len(f[0].Players) != 2 {
		t.Errorf("après reconnexion : %v", f)
	}
}

// Le message 2 reste accepté : converti en forme compacte, cible désignée par son siège ;
// un robot détruit est relayé DESTROYED ; HostMigration porte les dernières poses.
func TestLegacySnapshotAndMigration(t *testing.T) {
	h := combat(t)
	ids := sortedKeys(h.s.robots)
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, &matchpb.RobotSnapshot{Tick: 42, Robots: []*matchpb.RobotPose{
		{RobotId: ids[0], Position: vec(1.234, 0.5, -2), Yaw: 370.5, State: matchpb.RobotState_FIRING, TargetUserId: "p3", AimProgress: 0.5},
	}})
	h.advance(100 * time.Millisecond)
	pose := h.s.robots[ids[0]].pose
	if pose.Position.XCm != 123 || pose.Position.YCm != 50 || pose.Position.ZCm != -200 || pose.YawCdeg != 1050 || pose.TargetSeat != 3 || pose.AimProgress != 128 {
		t.Fatalf("forme compacte : %v", pose)
	}
	h.s.kill(h.s.members["host"], h.s.robots[ids[0]], h.now)
	h.drain()
	h.advance(100 * time.Millisecond)
	if f := frames(h, "p2", h.drain()); len(f) != 1 || f[0].Robots.Robots[0].State != matchpb.RobotState_DESTROYED {
		t.Errorf("robot détruit : %v", f)
	}
	h.s.Disconnect("host", h.now)
	out := h.drain()
	migrations := find(h, matchpb.OpCode_OP_CODE_HOST_MIGRATION, "p2", out, func() *matchpb.HostMigration { return &matchpb.HostMigration{} })
	if len(migrations) != 1 || migrations[0].LastSnapshot.Tick != 42 || len(migrations[0].LastSnapshot.Robots) != len(ids) {
		t.Fatalf("migration : %v", migrations)
	}
	first := migrations[0].LastSnapshot.Robots[0]
	if first.TargetUserId != "p3" || first.TargetSeat != 3 || first.Yaw != 10.5 || first.State != matchpb.RobotState_DESTROYED {
		t.Errorf("pose rendue : %v", first)
	}
	h.advance(100 * time.Millisecond)
	if f := frames(h, "p2", h.drain()); len(f) != 1 || !f[0].Robots.GetFull() {
		t.Errorf("trame complète après la migration : %v", f)
	}
	h.send("p3", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{})
	if codes := errorsTo(h, "p3", h.drain()); len(codes) != 1 || codes[0] != ErrNotHost {
		t.Errorf("robots compacts d'un autre que l'hôte : %v", codes)
	}
}

// Sièges : stables, le plus petit libre à l'entrée.
func TestSeats(t *testing.T) {
	h := combat(t)
	if h.s.seatOf("host") != 1 || h.s.seatOf("p2") != 2 || h.s.seatOf("p3") != 3 || h.s.userAt(2) != "p2" || h.s.userAt(0) != "" {
		t.Fatalf("sièges : %d %d %d", h.s.seatOf("host"), h.s.seatOf("p2"), h.s.seatOf("p3"))
	}
	h.s.Disconnect("p2", h.now)
	h.advance(31 * time.Second)
	h.join("p4")
	if h.s.seatOf("p4") != 2 || h.s.seatOf("p3") != 3 {
		t.Errorf("siège libéré repris : p4 au siège %d", h.s.seatOf("p4"))
	}
}
