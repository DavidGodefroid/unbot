package squad

import (
	"math"
	"slices"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// resumedFireDelay rend le délai entre la reprise d'un robot depuis pose et son prochain tir
// au plus tôt, comme RobotSystem.Resume (Game.Core) le reprend : Visée continue à la
// progression de l'instantané ; Tir finit la rafale et compte la pause pleine, puis une
// visée entière.
func (h *harness) resumedFireDelay(kind string, pose *matchpb.RobotPose) time.Duration {
	cfg := h.s.deps.Config.Robots.Robots[kind]
	seconds := cfg.ShotCooldownS + cfg.AimTimeS
	if pose.GetState() == matchpb.RobotState_AIMING {
		seconds = (1 - float64(pose.GetAimProgress())) * cfg.AimTimeS
	}
	return time.Duration(math.Ceil(seconds * float64(time.Second)))
}

// robotFire fait tirer robot sur p3 (siège 3) par userID et rend les refus.
func (h *harness) robotFire(userID string, robot, seq uint32, muzzle *matchpb.Vec3) []string {
	h.send(userID, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: robot, TargetSeat: 3, ShotSeq: seq, Muzzle: muzzle})
	return errorsTo(h, userID, h.drain())
}

// migratedPose fait perdre l'hôte et rend la pose de robot dans HostMigration.last_snapshot.
func (h *harness) migratedPose(robot uint32) *matchpb.RobotPose {
	h.t.Helper()
	h.s.Disconnect("host", h.now)
	migrations := find(h, matchpb.OpCode_OP_CODE_HOST_MIGRATION, "p2", h.drain(), func() *matchpb.HostMigration { return &matchpb.HostMigration{} })
	if len(migrations) != 1 || migrations[0].NewHostSeat != 2 {
		h.t.Fatalf("migration : %v", migrations)
	}
	for _, pose := range migrations[0].LastSnapshot.GetRobots() {
		if pose.GetRobotId() == robot {
			return pose
		}
	}
	h.t.Fatalf("robot %d absent de last_snapshot", robot)
	return nil
}

// aimAt fait envoyer par l'hôte une pose absolue de robot : en Visée à 0,95, à 5 m.
func (h *harness) aimAt(robot, seat uint32) {
	h.send("host", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{Tick: 7, Robots: []*matchpb.CompactRobotPose{{
		RobotId: robot, Position: &matchpb.CompactVec3{ZCm: 500}, State: matchpb.RobotState_AIMING, TargetSeat: seat, AimProgress: 242,
	}}})
}

// Issue #20 : un tir accepté après la dernière pose de l'hôte (« Visée à 0,95 ») met le
// robot en Tir, visée à zéro, cible du tir, dans HostMigration.last_snapshot. Le nouvel
// hôte qui le reprend attend la fin de rafale et la pause : son tir est accepté au moment
// où il le fait, jamais FIRE_RATE. Les trames relaient la pose de l'hôte, inchangée.
func TestRobotFiredAfterSnapshotResumesAfterPause(t *testing.T) {
	for _, kind := range []string{"SCOUT", "SOLDIER"} {
		t.Run(kind, func(t *testing.T) {
			h := combat(t)
			robot := h.robotOf(kind)
			h.advance(500 * time.Millisecond)
			h.aimAt(robot, 2)
			h.advance(time.Second / TickRate)
			h.drain()
			if codes := h.robotFire("host", robot, 9, vec(0, 1, 5)); len(codes) != 0 {
				t.Fatalf("tir de l'ancien hôte : %v", codes)
			}
			h.advance(time.Second / TickRate)
			for _, f := range frames(h, "p3", h.drain()) {
				if len(f.GetRobots().GetDeltas())+len(f.GetRobots().GetRobots()) != 0 {
					t.Errorf("pose de l'hôte changée par le tir : %v", f.Robots)
				}
			}
			pose := h.migratedPose(robot)
			if pose.State != matchpb.RobotState_FIRING || pose.AimProgress != 0 || pose.TargetSeat != 3 || pose.Position.GetZ() != 5 {
				t.Errorf("last_snapshot après le tir : %v", pose)
			}
			delay := h.resumedFireDelay(kind, pose)
			h.advance(delay)
			if codes := h.robotFire("p2", robot, 1, vec(0, 1, 5)); len(codes) != 0 {
				t.Errorf("tir du nouvel hôte %v après la reprise : %v", delay, codes)
			}
		})
	}
}

// Témoins : sans tir après la pose de l'hôte, la reprise continue la visée et tire tôt,
// accepté ; une pose de l'hôte reçue après le tir fait foi ; un robot détruit le reste.
func TestRobotSnapshotPoseAfterFire(t *testing.T) {
	h := combat(t)
	robot := h.robotOf("SCOUT")
	h.advance(500 * time.Millisecond)
	h.aimAt(robot, 3)
	pose := h.migratedPose(robot)
	if pose.State != matchpb.RobotState_AIMING || pose.AimProgress < 0.9 {
		t.Fatalf("last_snapshot sans tir : %v", pose)
	}
	h.advance(h.resumedFireDelay("SCOUT", pose))
	if codes := h.robotFire("p2", robot, 1, vec(0, 1, 5)); len(codes) != 0 {
		t.Errorf("tir du nouvel hôte : %v", codes)
	}

	h = combat(t)
	robot = h.robotOf("SCOUT")
	h.advance(500 * time.Millisecond)
	h.aimAt(robot, 2)
	h.robotFire("host", robot, 1, vec(0, 1, 5))
	repositioning := matchpb.RobotState_REPOSITIONING
	h.send("host", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{Tick: 8, Deltas: []*matchpb.RobotDelta{{RobotId: robot, DxCm: 10, State: &repositioning}}})
	if pose := h.migratedPose(robot); pose.State != repositioning || pose.TargetSeat != 2 || pose.AimProgress < 0.9 {
		t.Errorf("pose de l'hôte après le tir : %v", pose)
	}

	h = combat(t)
	robot = h.robotOf("SCOUT")
	h.advance(500 * time.Millisecond)
	h.aimAt(robot, 2)
	h.robotFire("host", robot, 1, vec(0, 1, 5))
	h.s.kill(h.s.members["p2"], h.s.robots[robot], h.now)
	if pose := h.migratedPose(robot); pose.State != matchpb.RobotState_DESTROYED {
		t.Errorf("robot détruit après son tir : %v", pose)
	}
}

// Issue #20 : shot_seq ne numérote les tirs que chez leur hôte. Le tir n°1 du nouvel hôte
// n'écrase pas un tir de l'ancien encore en attente du même robot et du même numéro : la
// cible règle les deux, dans l'ordre où ils lui ont été relayés. Répété : l'ordre ne doit
// pas tenir au hasard du parcours d'une table.
func TestRobotShotSeqPerHost(t *testing.T) {
	for round := range 10 {
		h := combat(t)
		robot := h.robotOf("SCOUT")
		// Portée de 6 m pour ce test : le tir de l'ancien hôte part de trop loin et manque,
		// celui du nouveau touche. L'ordre de règlement se voit aux dégâts.
		cfg := h.s.deps.Config.Robots.Robots["SCOUT"]
		cfg.WeaponRangeM = new(6.0)
		h.s.deps.Config.Robots.Robots["SCOUT"] = cfg
		h.advance(500 * time.Millisecond)
		if codes := h.robotFire("host", robot, 1, vec(0, 1, 50)); len(codes) != 0 {
			t.Fatalf("tir de l'ancien hôte : %v", codes)
		}
		h.advance(time.Second / TickRate)
		h.advance(h.resumedFireDelay("SCOUT", h.migratedPose(robot)))
		if codes := h.robotFire("p2", robot, 1, vec(0, 1, 5)); len(codes) != 0 {
			t.Fatalf("tir n°1 du nouvel hôte : %v", codes)
		}
		health := h.s.members["p3"].life.points()
		report := func(from string, robot, seq uint32, blocked bool) []string {
			h.send(from, matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: robot, ShotSeq: seq, Blocked: blocked})
			return errorsTo(h, from, h.drain())
		}
		for _, wrong := range []struct {
			from       string
			robot, seq uint32
		}{{"p2", robot, 1}, {"p3", robot + 1, 1}, {"p3", robot, 2}} {
			if codes := report(wrong.from, wrong.robot, wrong.seq, false); !slices.Equal(codes, []string{ErrUnknownShot}) {
				t.Errorf("rapport %v sans tir en attente : %v", wrong, codes)
			}
		}
		if codes := report("p3", robot, 1, true); len(codes) != 0 {
			t.Errorf("tir de l'ancien hôte : %v", codes)
		}
		if codes := report("p3", robot, 1, false); len(codes) != 0 {
			t.Errorf("tir du nouvel hôte : %v", codes)
		}
		if got, want := h.s.members["p3"].life.points(), health-int32(cfg.DamagePerShot); got != want {
			t.Fatalf("essai %d, vie de la cible : %d, attendu %d (tir de l'ancien hôte, bloqué, réglé le premier)", round, got, want)
		}
		if codes := report("p3", robot, 1, false); !slices.Equal(codes, []string{ErrUnknownShot}) {
			t.Errorf("troisième rapport : %v", codes)
		}
	}
}
