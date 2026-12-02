package squad

import (
	"math"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// fullInterval est la période des envois complets de robots (ADR 0010, point 6) :
// protocole du match, pas un réglage de jeu.
const fullInterval = 5 * time.Second

// seatOf rend le siège de userID, 0 s'il n'a pas de place.
func (s *Squad) seatOf(userID string) uint32 {
	if m := s.members[userID]; m != nil && !m.departed {
		return m.seat
	}
	return 0
}

// userAt rend le joueur assis au siège seat, "" s'il est libre.
func (s *Squad) userAt(seat uint32) string {
	for _, id := range s.order {
		if m := s.members[id]; seat != 0 && m.seat == seat && !m.departed {
			return id
		}
	}
	return ""
}

// freeSeat rend le plus petit siège libre, à partir de 1.
func (s *Squad) freeSeat() uint32 {
	for seat := uint32(1); ; seat++ {
		if s.userAt(seat) == "" {
			return seat
		}
	}
}

func compactVec(v *matchpb.Vec3) *matchpb.CompactVec3 {
	cm := func(f float32) int32 { return int32(math.Round(float64(f) * 100)) }
	return &matchpb.CompactVec3{XCm: cm(v.X), YCm: cm(v.Y), ZCm: cm(v.Z)}
}

// compactOf rend la forme compacte d'une pose du message 2, cible par son siège. Le lacet
// du message 2 est en radians (RobotPoseData.Yaw du contrat C#), celui de la forme
// compacte en centièmes de degré, ramené dans ]-360°, 360°[.
func (s *Squad) compactOf(pose *matchpb.RobotPose) *matchpb.CompactRobotPose {
	target := pose.GetTargetSeat()
	if target == 0 {
		target = s.seatOf(pose.GetTargetUserId())
	}
	return &matchpb.CompactRobotPose{
		RobotId: pose.GetRobotId(), Position: compactVec(pose.GetPosition()), State: pose.GetState(), TargetSeat: target,
		YawCdeg:     int32(math.Round(math.Mod(float64(pose.GetYaw())*180/math.Pi, 360) * 100)),
		AimProgress: uint32(math.Round(math.Max(0, math.Min(1, float64(pose.GetAimProgress()))) * 255)),
	}
}

// poseOf rend la pose du message 2 d'un robot, pour HostMigration : lacet en radians.
func (s *Squad) poseOf(c *matchpb.CompactRobotPose) *matchpb.RobotPose {
	return &matchpb.RobotPose{
		RobotId: c.GetRobotId(), Position: meters(c.GetPosition()), Yaw: float32(float64(c.GetYawCdeg()) / 100 * math.Pi / 180), State: c.GetState(),
		AimProgress: float32(c.GetAimProgress()) / 255, TargetSeat: c.GetTargetSeat(),
	}
}

func meters(c *matchpb.CompactVec3) *matchpb.Vec3 {
	return &matchpb.Vec3{X: float32(c.GetXCm()) / 100, Y: float32(c.GetYCm()) / 100, Z: float32(c.GetZCm()) / 100}
}

// moveRobot applique une pose de l'hôte : la première place le robot ; l'état « détruit »
// est celui du serveur ; sans position, la précédente est gardée.
func (s *Squad) moveRobot(r *robot, pose *matchpb.CompactRobotPose, now time.Time) {
	pose = proto.CloneOf(pose)
	if pose.Position == nil {
		if r.pose == nil {
			return
		}
		pose.Position = r.pose.Position
	}
	if r.destroyed {
		pose.State = matchpb.RobotState_DESTROYED
	}
	if r.placedAt.IsZero() {
		r.placedAt = now
	}
	r.pose, r.pos = pose, meters(pose.Position)
}

// robotSnapshot (message 2, gardé pour la compatibilité) et compactSnapshot (message 18)
// gardent les poses de l'hôte, relayées dans les ServerFrame.
func (s *Squad) robotSnapshot(snapshot *matchpb.RobotSnapshot, now time.Time) {
	compact := &matchpb.CompactRobotSnapshot{Tick: snapshot.GetTick()}
	for _, pose := range snapshot.GetRobots() {
		if finite(pose.GetPosition()) {
			compact.Robots = append(compact.Robots, s.compactOf(pose))
		}
	}
	s.compactSnapshot(compact, now)
}

// compactSnapshot applique les poses absolues, puis les variations de l'hôte, ajoutées à
// la dernière pose reçue de cet hôte sur cette connexion (ADR 0010, point 6). Il rend faux
// si une variation n'a pas de pose de base : elle est ignorée.
func (s *Squad) compactSnapshot(snapshot *matchpb.CompactRobotSnapshot, now time.Time) bool {
	s.hostTick = snapshot.GetTick()
	if len(snapshot.GetRobots())+len(snapshot.GetDeltas()) > 0 {
		s.hostHeard = now // l'hôte simule les robots (hostRobotsTimeout)
	}
	for _, pose := range snapshot.GetRobots() {
		if r := s.robots[pose.GetRobotId()]; r != nil {
			s.hostMove(r, pose, now)
		}
	}
	based := true
	for _, delta := range snapshot.GetDeltas() {
		if r := s.robots[delta.GetRobotId()]; r != nil && r.hostPose == nil {
			based = false
		} else if r != nil {
			s.hostMove(r, applyRobotDelta(r.hostPose, delta), now)
		}
	}
	return based
}

// hostMove retient pose comme la dernière pose de l'hôte pour r, puis l'applique.
func (s *Squad) hostMove(r *robot, pose *matchpb.CompactRobotPose, now time.Time) {
	pose = proto.CloneOf(pose)
	if pose.Position == nil {
		if r.pose == nil {
			return
		}
		pose.Position = r.pose.Position
	}
	r.hostPose, r.firedSeat = pose, 0
	s.moveRobot(r, pose, now)
}

// forgetHostPoses oublie les poses reçues de l'hôte : une variation suit toujours une pose
// absolue envoyée sur la même connexion du même hôte.
func (s *Squad) forgetHostPoses() {
	for _, r := range s.robots {
		r.hostPose = nil
	}
}

// lastSnapshot rend les poses connues des robots, pour HostMigration. Un robot dont le tir
// a été accepté après la dernière pose de l'hôte (« Visée à 0,95 », puis le tir) y est en
// Tir, visée à zéro, cible du tir : un nouvel hôte qui le reprend (RobotSystem.Resume)
// finit la rafale et compte sa pause pleine, au lieu de finir une visée déjà tirée et de
// voir son tir refusé par la cadence. Les trames relaient, elles, la pose de l'hôte telle
// qu'il l'a envoyée.
func (s *Squad) lastSnapshot() *matchpb.RobotSnapshot {
	snapshot := &matchpb.RobotSnapshot{Tick: s.hostTick}
	for _, id := range sortedKeys(s.robots) {
		r := s.robots[id]
		if r.pose == nil {
			continue
		}
		pose := s.poseOf(r.pose)
		if r.firedSeat != 0 && pose.State != matchpb.RobotState_DESTROYED {
			pose.State, pose.AimProgress, pose.TargetSeat = matchpb.RobotState_FIRING, 0, r.firedSeat
		}
		snapshot.Robots = append(snapshot.Robots, pose)
	}
	return snapshot
}

// next rend l'échéance suivante d'une cadence ; après un retard, la cadence repart de now.
func next(due time.Time, interval time.Duration, now time.Time) time.Time {
	if due = due.Add(interval); due.Before(now) {
		return now.Add(interval)
	}
	return due
}
