package squad

import (
	"math"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// Cadences de l'ADR 0008, point 9 (protocole du match, pas des réglages de jeu) : un
// ServerFrame par client à 10 Hz ; robots et coéquipiers complets une fois par seconde.
const (
	frameInterval = 100 * time.Millisecond
	fullInterval  = time.Second
)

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

// compactOf rend la forme compacte d'une pose du message 2, cible par son siège.
func (s *Squad) compactOf(pose *matchpb.RobotPose) *matchpb.CompactRobotPose {
	target := pose.GetTargetSeat()
	if target == 0 {
		target = s.seatOf(pose.GetTargetUserId())
	}
	return &matchpb.CompactRobotPose{
		RobotId: pose.GetRobotId(), Position: compactVec(pose.GetPosition()), State: pose.GetState(), TargetSeat: target,
		YawCdeg:     int32(math.Round(math.Mod(float64(pose.GetYaw()), 360) * 100)),
		AimProgress: uint32(math.Round(math.Max(0, math.Min(1, float64(pose.GetAimProgress()))) * 255)),
	}
}

// poseOf rend la pose du message 2 d'un robot, pour HostMigration.
func (s *Squad) poseOf(c *matchpb.CompactRobotPose) *matchpb.RobotPose {
	return &matchpb.RobotPose{
		RobotId: c.GetRobotId(), Position: meters(c.GetPosition()), Yaw: float32(c.GetYawCdeg()) / 100, State: c.GetState(),
		TargetUserId: s.userAt(c.GetTargetSeat()), AimProgress: float32(c.GetAimProgress()) / 255, TargetSeat: c.GetTargetSeat(),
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
	r.changed = r.changed || !proto.Equal(r.pose, pose)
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

func (s *Squad) compactSnapshot(snapshot *matchpb.CompactRobotSnapshot, now time.Time) {
	s.hostTick = snapshot.GetTick()
	for _, pose := range snapshot.GetRobots() {
		if r := s.robots[pose.GetRobotId()]; r != nil {
			s.moveRobot(r, pose, now)
		}
	}
}

// lastSnapshot rend les poses connues des robots, pour HostMigration.
func (s *Squad) lastSnapshot() *matchpb.RobotSnapshot {
	snapshot := &matchpb.RobotSnapshot{Tick: s.hostTick}
	for _, id := range sortedKeys(s.robots) {
		if r := s.robots[id]; r.pose != nil {
			snapshot.Robots = append(snapshot.Robots, s.poseOf(r.pose))
		}
	}
	return snapshot
}

// stepFrames envoie à 10 Hz un ServerFrame à chaque joueur connecté : PlayerState des
// autres membres et robots qui ont changé depuis la trame précédente ; tout, une fois par
// seconde et après une entrée, une reconnexion ou une migration d'hôte.
func (s *Squad) stepFrames(now time.Time) {
	if now.Before(s.nextFrame) {
		return
	}
	s.nextFrame = next(s.nextFrame, frameInterval, now)
	full := !now.Before(s.nextFull)
	if full {
		s.nextFull = next(s.nextFull, fullInterval, now)
	}
	s.frame++
	for _, id := range s.order {
		m := s.members[id]
		if m.life != nil && m.state != nil && m.state.Status != m.life.shownStatus() {
			m.state.Status, m.stateChanged = m.life.shownStatus(), true
		}
	}
	for _, id := range s.order {
		if m := s.members[id]; m.connected {
			s.sendFrame(m, full || m.needFull)
			m.needFull = false
		}
	}
	for _, m := range s.members {
		m.stateChanged = false
	}
	for _, r := range s.robots {
		r.changed = false
	}
}

func (s *Squad) sendFrame(to *member, whole bool) {
	frame := &matchpb.ServerFrame{Tick: s.frame}
	for _, id := range s.order {
		if m := s.members[id]; id != to.userID && m.state != nil && !m.departed && (whole || m.stateChanged) {
			frame.Players = append(frame.Players, m.state)
		}
	}
	robots := &matchpb.CompactRobotSnapshot{Tick: s.hostTick, Full: whole}
	for _, id := range sortedKeys(s.robots) {
		if r := s.robots[id]; r.pose != nil && (whole || r.changed) {
			robots.Robots = append(robots.Robots, r.pose)
		}
	}
	if whole || len(robots.Robots) > 0 {
		frame.Robots = robots
	}
	if len(frame.Players) > 0 || frame.Robots != nil {
		s.send(matchpb.OpCode_OP_CODE_SERVER_FRAME, frame, []string{to.userID}, "")
	}
}

// next rend l'échéance suivante d'une cadence ; après un retard, la cadence repart de now.
func next(due time.Time, interval time.Duration, now time.Time) time.Time {
	if due = due.Add(interval); due.Before(now) {
		return now.Add(interval)
	}
	return due
}
