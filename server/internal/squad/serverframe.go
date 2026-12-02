package squad

import (
	"slices"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// ServerFrame de l'ADR 0010 (point 5) : à chaque pas du match, chaque joueur connecté
// reçoit au plus une trame, et seulement si elle a du nouveau pour lui :
//   - les PlayerState reçus depuis la trame précédente, en variation (deltas.go) ; au
//     premier envoi après sa connexion, la dernière pose de chaque membre ;
//   - les robots changés, en variation depuis la dernière pose de ce robot envoyée à ce
//     joueur ; tous les robots en poses absolues toutes les 5 s et après une entrée, une
//     reprise ou une migration d'hôte. L'hôte, qui les déplace, ne les reçoit pas ;
//   - les événements du pas qui lui sont destinés (messages 3, 6, 7, 8 et 13), dans l'ordre
//     où le serveur les a produits.
//
// Les WaveState du pas partent après ses trames (Drain) : à la fin d'un groupe, chacun
// reçoit le dernier KillConfirmed et l'état DESTROYED de chaque robot avant l'entracte.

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

// resetFrames repart de zéro pour un joueur qui (re)vient : rien d'envoyé, robots complets.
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

// robotsFor rend les robots de la trame de to, nil sans rien à envoyer.
func (s *Squad) robotsFor(to *member, full bool) *matchpb.CompactRobotSnapshot {
	snapshot := &matchpb.CompactRobotSnapshot{Tick: s.hostTick, Full: full}
	for _, id := range sortedKeys(s.robots) {
		r, sent := s.robots[id], to.sentRobots[id]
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
