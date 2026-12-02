package squad

import (
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// Handle traite un message reçu de userID. Un message refusé vaut à son émetteur un
// MatchError ; au-delà de la limite de débit, les messages sont ignorés et l'émetteur en
// est averti au plus une fois par seconde.
func (s *Squad) Handle(userID string, op int64, data []byte, now time.Time) {
	m := s.members[userID]
	if m == nil || !m.connected || m.life == nil {
		return
	}
	if !m.allow(now) {
		if now.Sub(m.warned) >= time.Second {
			m.warned = now
			s.fail(userID, ErrRateLimited, "trop de messages")
		}
		return
	}
	var msg proto.Message
	if op < 0 || op > int64(matchpb.OpCode_OP_CODE_MATCH_ERROR) {
		op = 0
	}
	switch matchpb.OpCode(op) {
	case matchpb.OpCode_OP_CODE_PLAYER_STATE:
		msg = &matchpb.PlayerState{}
	case matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT:
		msg = &matchpb.RobotSnapshot{}
	case matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT:
		msg = &matchpb.RobotFireIntent{}
	case matchpb.OpCode_OP_CODE_DAMAGE_REPORT:
		msg = &matchpb.DamageReport{}
	case matchpb.OpCode_OP_CODE_SHOT_CLAIM:
		msg = &matchpb.ShotClaim{}
	case matchpb.OpCode_OP_CODE_PLACEMENT_REPORT:
		msg = &matchpb.PlacementReport{}
	case matchpb.OpCode_OP_CODE_PICKUP_CLAIM:
		msg = &matchpb.PickupClaim{}
	case matchpb.OpCode_OP_CODE_COLOC_SAMPLE:
		msg = &matchpb.ColocSample{}
	default:
		s.fail(userID, ErrInvalidMessage, "code d'opération non accepté du client")
		return
	}
	if err := proto.Unmarshal(data, msg); err != nil {
		s.fail(userID, ErrInvalidMessage, "message illisible")
		return
	}
	switch msg := msg.(type) {
	case *matchpb.PlayerState:
		s.playerState(m, msg)
	case *matchpb.RobotSnapshot:
		s.robotSnapshot(userID, msg, now)
	case *matchpb.RobotFireIntent:
		s.robotFire(userID, msg, now)
	case *matchpb.DamageReport:
		s.damageReport(m, msg, now)
	case *matchpb.ShotClaim:
		s.shotClaim(m, msg, now)
	case *matchpb.PlacementReport:
		s.placement(userID, msg, now)
	case *matchpb.PickupClaim:
		s.pickupClaim(m, msg, now)
	case *matchpb.ColocSample:
		msg.FromUserId, msg.ServerTimeMs = userID, uint64(now.UnixMilli()) //nolint:gosec // date positive
		s.send(matchpb.OpCode_OP_CODE_COLOC_SAMPLE, msg, nil, userID)
	}
}

// playerState garde la pose et l'arme du joueur, et relaie son état aux autres avec le
// statut tenu par le serveur : un client ne se déclare pas en vie quand il est à terre.
// Il peut seulement se mettre en pause.
func (s *Squad) playerState(m *member, state *matchpb.PlayerState) {
	if finite(state.GetPosition()) {
		m.pos = state.GetPosition()
	}
	m.weapon = state.GetWeapon().String()
	m.life.paused = state.GetStatus() == matchpb.PlayerStatus_PAUSED
	m.life.cover = state.GetInCover()
	state.Status = m.life.shownStatus()
	s.send(matchpb.OpCode_OP_CODE_PLAYER_STATE, state, nil, m.userID)
}

// robotSnapshot garde le dernier instantané de l'hôte (pour une migration) et les
// positions des robots, et le relaie aux autres. L'état « détruit » est celui du serveur.
func (s *Squad) robotSnapshot(userID string, snapshot *matchpb.RobotSnapshot, now time.Time) {
	if userID != s.host {
		s.fail(userID, ErrNotHost, "seul l'hôte déplace les robots")
		return
	}
	for _, pose := range snapshot.GetRobots() {
		r := s.robots[pose.GetRobotId()]
		switch {
		case r == nil:
		case r.destroyed:
			pose.State = matchpb.RobotState_DESTROYED
		case finite(pose.GetPosition()):
			if r.placedAt.IsZero() {
				r.placedAt = now
			}
			r.pos = pose.GetPosition()
		}
	}
	s.snapshot = snapshot
	s.send(matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, snapshot, nil, userID)
}

// robotFire retient le tir d'un robot de l'hôte en attendant le DamageReport de sa
// cible, et le relaie à tous les autres joueurs (la cible comprise).
func (s *Squad) robotFire(userID string, intent *matchpb.RobotFireIntent, now time.Time) {
	r := s.robots[intent.GetRobotId()]
	target := s.members[intent.GetTargetUserId()]
	switch {
	case userID != s.host:
		s.fail(userID, ErrNotHost, "seul l'hôte fait tirer les robots")
	case s.phase != matchpb.MatchPhase_ENCOUNTER || r == nil || r.placedAt.IsZero():
		s.fail(userID, ErrUnknownRobot, "robot inconnu ou pas encore placé")
	case r.destroyed:
		s.fail(userID, ErrRobotDestroyed, "robot détruit")
	case target == nil || !target.connected || target.life == nil || !target.life.canPlay():
		s.fail(userID, ErrNotAlive, "cible absente ou hors jeu")
	default:
		s.shots[shotKey{intent.GetRobotId(), intent.GetShotSeq()}] = robotShot{target: target.userID, muzzle: intent.GetMuzzle(), at: now}
		s.send(matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, intent, nil, userID)
	}
}

// damageReport applique le tir d'un robot que sa cible déclare non bloqué. Les dégâts
// sont ceux du type du robot ; hors de la portée de son arme, le tir manque.
func (s *Squad) damageReport(m *member, report *matchpb.DamageReport, now time.Time) {
	key := shotKey{report.GetRobotId(), report.GetShotSeq()}
	shot, found := s.shots[key]
	if !found || shot.target != m.userID {
		s.fail(m.userID, ErrUnknownShot, "aucun tir de robot en attente vers ce joueur")
		return
	}
	delete(s.shots, key)
	r := s.robots[report.GetRobotId()]
	if report.GetBlocked() || r == nil {
		return
	}
	cfg := s.deps.Config.Robots.Robots[r.kind]
	if cfg.WeaponRangeM != nil && m.pos != nil && finite(shot.muzzle) && distance(shot.muzzle, m.pos) > *cfg.WeaponRangeM+originToleranceM {
		return
	}
	downed := m.life.damage(cfg.DamagePerShot)
	if downed {
		s.broadcast(matchpb.OpCode_OP_CODE_DOWNED_STATE, &matchpb.DownedState{UserId: m.userID, RemainingMs: m.life.remainingMs()})
	}
	s.sendScore(m, now)
}
