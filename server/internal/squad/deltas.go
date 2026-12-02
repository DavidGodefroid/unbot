package squad

import (
	"slices"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// ServerFrame de l'ADR 0010 (points 5 et 6) : à chaque pas du match, chaque joueur
// connecté reçoit au plus une trame, et seulement si elle a du nouveau pour lui :
//   - les PlayerState reçus depuis la trame précédente, en variation (PlayerDelta) depuis la
//     dernière pose de ce siège envoyée à ce joueur sur la même connexion, en pose absolue au
//     premier envoi, si le tick recule ou si la pose n'est pas compacte ;
//   - les robots changés, en variation (RobotDelta) depuis la dernière pose de ce robot
//     envoyée à ce joueur ; tous en poses absolues toutes les 5 s et après une entrée, une
//     reprise ou une migration d'hôte. L'hôte, qui les déplace, ne les reçoit pas ;
//   - les événements du pas qui lui sont destinés (messages 3, 6, 7, 8 et 13).
// Les variations se calculent sur les valeurs entières : rejouées par le client, elles
// redonnent exactement les poses envoyées.

// seatPose est la pose d'un siège telle qu'un joueur l'a reçue : base des variations.
type seatPose struct {
	compact    bool // pose compacte : une variation peut suivre
	tick       uint32
	x, y, z    int32
	yaw, pitch int32
	weapon     matchpb.WeaponId
	status     matchpb.PlayerStatus
	cover      bool
}

func poseOfState(state *matchpb.PlayerState) *seatPose {
	p := state.GetPositionCm()
	return &seatPose{
		compact: p != nil, tick: state.GetTick(), x: p.GetXCm(), y: p.GetYCm(), z: p.GetZCm(),
		yaw: state.GetYawCdeg(), pitch: state.GetPitchCdeg(), weapon: state.GetWeapon(), status: state.GetStatus(), cover: state.GetInCover(),
	}
}

// frameEvent est un événement du pas, envoyé dans les ServerFrame de ses destinataires :
// to nil désigne tous les joueurs connectés, sauf except.
type frameEvent struct {
	msg    proto.Message
	to     []string
	except string
}

func (e frameEvent) addressedTo(userID string) bool {
	if e.to == nil {
		return userID != e.except
	}
	return slices.Contains(e.to, userID)
}

// frameEventOps sont les messages envoyés dans ServerFrame au lieu d'être envoyés seuls.
var frameEventOps = map[matchpb.OpCode]bool{
	matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT: true, matchpb.OpCode_OP_CODE_ROBOT_DAMAGED: true,
	matchpb.OpCode_OP_CODE_KILL_CONFIRMED: true, matchpb.OpCode_OP_CODE_SCORE_UPDATE: true, matchpb.OpCode_OP_CODE_DOWNED_STATE: true,
}

// resetFrames repart de zéro pour un joueur qui (re)vient : aucune base, robots complets.
func (m *member) resetFrames() {
	m.sentSeats, m.sentRobots, m.needFull = map[uint32]*seatPose{}, map[uint32]*matchpb.CompactRobotPose{}, true
}

// stepFrames envoie le ServerFrame du pas à chaque joueur connecté qui a du nouveau.
func (s *Squad) stepFrames(now time.Time) {
	s.frame++
	full := !now.Before(s.nextFull)
	if full {
		s.nextFull = next(s.nextFull, fullInterval, now)
	}
	for _, id := range s.order {
		m := s.members[id]
		if m.life != nil && m.state != nil && m.state.Status != m.life.shownStatus() {
			m.state.Status, m.stateChanged = m.life.shownStatus(), true
		}
	}
	events := s.events
	s.events = nil
	for _, id := range s.order {
		if m := s.members[id]; m.connected {
			s.sendFrame(m, full || m.needFull, events)
			m.needFull = false
		}
	}
	for _, m := range s.members {
		m.stateChanged = false
	}
}

func (s *Squad) sendFrame(to *member, full bool, events []frameEvent) {
	frame := &matchpb.ServerFrame{Tick: s.frame}
	for _, id := range s.order {
		m := s.members[id]
		if base := to.sentSeats[m.seat]; id != to.userID && m.state != nil && !m.departed && (m.stateChanged || base == nil) {
			addPlayer(frame, to, m, base)
		}
	}
	if to.userID != s.host {
		frame.Robots = s.robotsFor(to, full)
	}
	for _, e := range events {
		if !e.addressedTo(to.userID) {
			continue
		}
		switch msg := e.msg.(type) {
		case *matchpb.RobotFireIntent:
			frame.FireIntents = append(frame.FireIntents, msg)
		case *matchpb.RobotDamaged:
			frame.RobotsDamaged = append(frame.RobotsDamaged, msg)
		case *matchpb.KillConfirmed:
			frame.Kills = append(frame.Kills, msg)
		case *matchpb.ScoreUpdate:
			frame.Scores = append(frame.Scores, msg)
		case *matchpb.DownedState:
			frame.Downed = append(frame.Downed, msg)
		}
	}
	if frame.Robots != nil || len(frame.Players)+len(frame.PlayerDeltas)+len(frame.FireIntents)+len(frame.RobotsDamaged)+
		len(frame.Kills)+len(frame.Scores)+len(frame.Downed) > 0 {
		s.send(matchpb.OpCode_OP_CODE_SERVER_FRAME, frame, []string{to.userID}, "")
	}
}

// addPlayer ajoute la pose de m à la trame de to : variation depuis base si elle est
// possible, pose absolue sinon.
func addPlayer(frame *matchpb.ServerFrame, to, m *member, base *seatPose) {
	pose := poseOfState(m.state)
	to.sentSeats[m.seat] = pose
	if !pose.compact || base == nil || !base.compact || pose.tick < base.tick {
		frame.Players = append(frame.Players, m.state)
		return
	}
	delta := &matchpb.PlayerDelta{
		Seat: m.seat, Dtick: pose.tick - base.tick, DxCm: pose.x - base.x, DyCm: pose.y - base.y, DzCm: pose.z - base.z,
		DyawCdeg: pose.yaw - base.yaw, DpitchCdeg: pose.pitch - base.pitch,
	}
	if pose.weapon != base.weapon {
		delta.Weapon = &pose.weapon
	}
	if pose.status != base.status {
		delta.Status = &pose.status
	}
	if pose.cover != base.cover {
		delta.InCover = &pose.cover
	}
	frame.PlayerDeltas = append(frame.PlayerDeltas, delta)
}

// robotsFor rend les robots de la trame de to, nil sans rien à envoyer.
func (s *Squad) robotsFor(to *member, full bool) *matchpb.CompactRobotSnapshot {
	snapshot := &matchpb.CompactRobotSnapshot{Tick: s.hostTick, Full: full}
	for _, id := range sortedKeys(s.robots) {
		r := s.robots[id]
		sent := to.sentRobots[id]
		switch {
		case r.pose == nil:
			continue
		case full || sent == nil:
			snapshot.Robots = append(snapshot.Robots, r.pose)
		case !proto.Equal(sent, r.pose):
			snapshot.Deltas = append(snapshot.Deltas, robotDelta(sent, r.pose))
		default:
			continue
		}
		to.sentRobots[id] = proto.CloneOf(r.pose)
	}
	if len(snapshot.Robots) == 0 && len(snapshot.Deltas) == 0 && !to.needFull {
		return nil
	}
	return snapshot
}

// robotDelta rend la variation qui mène de base à pose.
func robotDelta(base, pose *matchpb.CompactRobotPose) *matchpb.RobotDelta {
	from, to := base.GetPosition(), pose.GetPosition()
	delta := &matchpb.RobotDelta{
		RobotId: pose.GetRobotId(), DxCm: to.GetXCm() - from.GetXCm(), DyCm: to.GetYCm() - from.GetYCm(), DzCm: to.GetZCm() - from.GetZCm(),
		DyawCdeg: pose.GetYawCdeg() - base.GetYawCdeg(),
	}
	if pose.GetState() != base.GetState() {
		delta.State = ptr(pose.GetState())
	}
	if pose.GetTargetSeat() != base.GetTargetSeat() {
		delta.TargetSeat = ptr(pose.GetTargetSeat())
	}
	if pose.GetAimProgress() != base.GetAimProgress() {
		delta.AimProgress = ptr(pose.GetAimProgress())
	}
	return delta
}

func ptr[T any](v T) *T { return &v }

// applyRobotDelta rend la pose obtenue en ajoutant delta à base.
func applyRobotDelta(base *matchpb.CompactRobotPose, delta *matchpb.RobotDelta) *matchpb.CompactRobotPose {
	pose := proto.CloneOf(base)
	from := base.GetPosition()
	pose.Position = &matchpb.CompactVec3{XCm: from.GetXCm() + delta.GetDxCm(), YCm: from.GetYCm() + delta.GetDyCm(), ZCm: from.GetZCm() + delta.GetDzCm()}
	pose.YawCdeg += delta.GetDyawCdeg()
	if delta.State != nil {
		pose.State = delta.GetState()
	}
	if delta.TargetSeat != nil {
		pose.TargetSeat = delta.GetTargetSeat()
	}
	if delta.AimProgress != nil {
		pose.AimProgress = delta.GetAimProgress()
	}
	return pose
}
