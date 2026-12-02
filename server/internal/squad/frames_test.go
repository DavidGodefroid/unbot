package squad

import (
	"math"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

func frames(h *harness, userID string, out []Outgoing) []*matchpb.ServerFrame {
	return find(h, matchpb.OpCode_OP_CODE_SERVER_FRAME, userID, out, func() *matchpb.ServerFrame { return &matchpb.ServerFrame{} })
}

// ADR 0010, points 5 et 6 : une trame à chaque pas du match qui a du nouveau pour son
// destinataire, avec les seuls PlayerState reçus depuis la trame précédente et les robots
// changés ; tous les robots toutes les 5 s et après une reprise ou une migration ; l'hôte
// ne reçoit pas les robots.
func TestServerFrameEveryStep(t *testing.T) {
	h := combat(t)
	ids := sortedKeys(h.s.robots)
	h.advance(time.Second)
	h.drain()
	var out []Outgoing
	quietFull := 0
	for i := 0; i < 150; i++ { // 10 s à 15 Hz ; p2 et l'hôte envoient 10 fois par seconde
		if i%3 != 2 {
			h.send("p2", matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Tick: uint32(3 * i), Position: vec(3, 1.5, float32(i)/100)})                   //nolint:gosec // petit entier
			h.send("host", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{Tick: uint32(2 * i), Robots: []*matchpb.CompactRobotPose{ //nolint:gosec // petit entier
				{RobotId: ids[0], Position: &matchpb.CompactVec3{XCm: int32(i), ZCm: 500}, State: matchpb.RobotState_AIMING, TargetSeat: 2}, //nolint:gosec // petit entier
			}})
		}
		h.advance(time.Second / TickRate)
		step := h.drain()
		out = append(out, step...)
		got := frames(h, "p3", step)
		quiet := i%3 == 2 // rien de reçu à ce pas : seul un envoi complet part
		if len(got) > 1 || (!quiet && len(got) != 1) || (quiet && len(got) == 1 && !got[0].Robots.GetFull()) {
			t.Fatalf("pas %d : %v", i, got)
		}
		if quiet && len(got) == 1 {
			quietFull++
		}
	}
	got := frames(h, "p3", out)
	full := 0
	for k, f := range got {
		if k > 0 && f.Tick <= got[k-1].Tick {
			t.Fatalf("numéros de pas : %d après %d", f.Tick, got[k-1].Tick)
		}
		if f.Robots.GetFull() {
			full++
			if len(f.Robots.Robots) != len(ids) {
				t.Errorf("trame complète : %d robots", len(f.Robots.Robots))
			}
			continue
		}
		if len(f.Players) != 1 || f.Players[0].Seat != 2 || len(f.Robots.GetDeltas()) != 1 || f.Robots.Deltas[0].RobotId != ids[0] {
			t.Fatalf("trame : %v", f)
		}
	}
	if len(got)-quietFull != 100 || full != 2 {
		t.Errorf("%d trames en 150 pas (100 plus les envois complets des pas sans nouveau), %d complètes (2 attendues)", len(got), full)
	}
	for _, f := range frames(h, "host", out) {
		if f.Robots != nil {
			t.Fatalf("robots envoyés à l'hôte : %v", f)
		}
	}
	if relayed := find(h, matchpb.OpCode_OP_CODE_PLAYER_STATE, "", out, func() *matchpb.PlayerState { return &matchpb.PlayerState{} }); len(relayed) != 0 {
		t.Errorf("%d PlayerState relayés un par un", len(relayed))
	}
	// Reprise : le dernier PlayerState de chacun et tous les robots, au seul joueur revenu.
	h.s.Disconnect("p3", h.now)
	h.s.Connect("p3", h.now)
	h.advance(time.Second / TickRate)
	out = h.drain()
	if f := frames(h, "p3", out); len(f) != 1 || !f[0].Robots.GetFull() || len(f[0].Players) != 2 {
		t.Errorf("après la reprise : %v", f)
	}
	if f := frames(h, "p2", out); len(f) != 1 || f[0].Robots != nil || len(f[0].Players) != 0 || len(f[0].Scores) != 1 {
		t.Errorf("p2 ne reçoit que le score du joueur revenu : %v", f)
	}
	h.s.Disconnect("host", h.now)
	h.advance(time.Second / TickRate)
	if f := frames(h, "p3", h.drain()); len(f) != 1 || !f[0].Robots.GetFull() {
		t.Errorf("après la migration : %v", f)
	}
}

// ADR 0010, point 5 : les événements du pas partent dans la trame de leurs destinataires,
// plus jamais seuls.
func TestEventsInFrames(t *testing.T) {
	h := combat(t)
	soldier := h.robotOf("SOLDIER")
	h.advance(3 * time.Second)
	h.drain()
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: soldier, TargetUserId: "p3", Muzzle: vec(0, 1.3, 5), ShotSeq: 1})
	h.send("p3", matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: soldier, ShotSeq: 1})
	h.shoot("host", soldier)
	out := h.s.Drain() // avant la fin du pas
	h.out = append(h.out, out...)
	for _, o := range out {
		if frameEventOps[o.Op] || o.Op == matchpb.OpCode_OP_CODE_SERVER_FRAME {
			t.Errorf("message %v envoyé avant la fin du pas", o.Op)
		}
	}
	h.advance(time.Second / TickRate)
	f := frames(h, "p3", h.drain())
	if len(f) != 1 || len(f[0].FireIntents) != 1 || len(f[0].RobotsDamaged) != 1 || len(f[0].Scores) != 1 || f[0].Scores[0].Seat != 3 {
		t.Fatalf("trame de p3 : %v", f)
	}
	h.join("p4") // le nouveau venu reçoit le score de chacun, les autres le sien
	h.advance(time.Second / TickRate)
	out = h.drain()
	if scores := find(h, matchpb.OpCode_OP_CODE_SCORE_UPDATE, "p4", out, func() *matchpb.ScoreUpdate { return &matchpb.ScoreUpdate{} }); len(scores) != 4 {
		t.Errorf("scores reçus par l'entrant : %v", scores)
	}
	if scores := find(h, matchpb.OpCode_OP_CODE_SCORE_UPDATE, "p2", out, func() *matchpb.ScoreUpdate { return &matchpb.ScoreUpdate{} }); len(scores) != 1 || scores[0].Seat != 4 {
		t.Errorf("scores reçus par p2 : %v", scores)
	}
}

// Le message 2 reste accepté : converti en forme compacte, cible désignée par son siège ;
// un robot détruit est relayé DESTROYED ; HostMigration porte les dernières poses.
func TestLegacySnapshotAndMigration(t *testing.T) {
	h := combat(t)
	ids := sortedKeys(h.s.robots)
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, &matchpb.RobotSnapshot{Tick: 42, Robots: []*matchpb.RobotPose{
		{RobotId: ids[0], Position: vec(1.234, 0.5, -2), Yaw: float32(370.5 * math.Pi / 180), State: matchpb.RobotState_FIRING, TargetUserId: "p3", AimProgress: 0.5},
	}})
	h.advance(100 * time.Millisecond)
	pose := h.s.robots[ids[0]].pose
	if pose.Position.XCm != 123 || pose.Position.YCm != 50 || pose.Position.ZCm != -200 || pose.YawCdeg != 1050 || pose.TargetSeat != 3 || pose.AimProgress != 128 {
		t.Fatalf("forme compacte : %v", pose)
	}
	h.s.kill(h.s.members["host"], h.s.robots[ids[0]], h.now)
	h.drain()
	h.advance(time.Second / TickRate)
	if f := frames(h, "p2", h.drain()); len(f) != 1 || f[0].Robots.Deltas[0].GetState() != matchpb.RobotState_DESTROYED {
		t.Errorf("robot détruit : %v", f)
	}
	h.s.Disconnect("host", h.now)
	out := h.drain()
	migrations := find(h, matchpb.OpCode_OP_CODE_HOST_MIGRATION, "p2", out, func() *matchpb.HostMigration { return &matchpb.HostMigration{} })
	if len(migrations) != 1 || migrations[0].LastSnapshot.Tick != 42 || len(migrations[0].LastSnapshot.Robots) != len(ids) {
		t.Fatalf("migration : %v", migrations)
	}
	first := migrations[0].LastSnapshot.Robots[0]
	if first.TargetUserId != "" || first.TargetSeat != 3 || math.Abs(float64(first.Yaw)-10.5*math.Pi/180) > 1e-6 || first.State != matchpb.RobotState_DESTROYED {
		t.Errorf("pose rendue : %v", first)
	}
	h.send("p3", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{})
	if codes := errorsTo(h, "p3", h.drain()); len(codes) != 1 || codes[0] != ErrNotHost {
		t.Errorf("robots compacts d'un autre que l'hôte : %v", codes)
	}
}

// RobotPose.yaw est en radians (contrat C#, RobotPoseData.Yaw), la pose compacte en
// centièmes de degré : aller-retour par compactOf et poseOf, au centième de degré près,
// l'angle ramené dans ]-360°, 360°[ comme avant.
func TestRobotYawRadiansRoundTrip(t *testing.T) {
	h := combat(t)
	for _, c := range []struct {
		radians float64
		cdeg    int32
		backDeg float64
	}{
		{0, 0, 0}, {math.Pi / 2, 9000, 90}, {-math.Pi / 2, -9000, -90}, {math.Pi, 18000, 180},
		{1, 5730, 57.30}, {-3, -17189, -171.89}, {2*math.Pi + 0.1, 573, 5.73},
	} {
		compact := h.s.compactOf(&matchpb.RobotPose{RobotId: 1, Position: vec(0, 0, 0), Yaw: float32(c.radians)})
		back := h.s.poseOf(compact)
		if compact.YawCdeg != c.cdeg || math.Abs(float64(back.Yaw)-c.backDeg*math.Pi/180) > 1e-6 {
			t.Errorf("%g rad : %d cdeg puis %g rad ; attendu %d cdeg puis %g rad", c.radians, compact.YawCdeg, back.Yaw, c.cdeg, c.backDeg*math.Pi/180)
		}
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
