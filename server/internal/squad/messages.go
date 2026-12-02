package squad

import (
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// decoders donne le message de chaque code d'opération accepté d'un client.
var decoders = map[matchpb.OpCode]func() proto.Message{
	matchpb.OpCode_OP_CODE_PLAYER_STATE:           func() proto.Message { return &matchpb.PlayerState{} },
	matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT:         func() proto.Message { return &matchpb.RobotSnapshot{} },
	matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT: func() proto.Message { return &matchpb.CompactRobotSnapshot{} },
	matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT:      func() proto.Message { return &matchpb.RobotFireIntent{} },
	matchpb.OpCode_OP_CODE_DAMAGE_REPORT:          func() proto.Message { return &matchpb.DamageReport{} },
	matchpb.OpCode_OP_CODE_SHOT_CLAIM:             func() proto.Message { return &matchpb.ShotClaim{} },
	matchpb.OpCode_OP_CODE_PLACEMENT_REPORT:       func() proto.Message { return &matchpb.PlacementReport{} },
	matchpb.OpCode_OP_CODE_PICKUP_CLAIM:           func() proto.Message { return &matchpb.PickupClaim{} },
	matchpb.OpCode_OP_CODE_COLOC_SAMPLE:           func() proto.Message { return &matchpb.ColocSample{} },
	matchpb.OpCode_OP_CODE_CLIENT_FRAME:           func() proto.Message { return &matchpb.ClientFrame{} },
}

// isState dit si op est un message d'état (1, 2, 18, 20) : jamais relayé tel quel, seul le
// dernier compte (ADR 0008, points 9 et 10 ; ADR 0010, point 5).
func isState(op matchpb.OpCode) bool {
	return op == matchpb.OpCode_OP_CODE_PLAYER_STATE || op == matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT ||
		op == matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT || op == matchpb.OpCode_OP_CODE_CLIENT_FRAME
}

// Handle traite un message reçu de userID. Un message refusé vaut à son émetteur un
// MatchError. Les messages d'événement passent par la limite de débit de l'émetteur : au-
// delà, ils sont ignorés et l'émetteur en est averti au plus une fois par seconde. Les
// messages d'état n'y passent pas ; leurs refus sont signalés au plus une fois par seconde.
func (s *Squad) Handle(userID string, op int64, data []byte, now time.Time) {
	m := s.members[userID]
	if m == nil || !m.connected || m.life == nil {
		return
	}
	code := matchpb.OpCode_OP_CODE_UNSPECIFIED
	if op > 0 && op <= int64(matchpb.OpCode_OP_CODE_CLIENT_FRAME) {
		code = matchpb.OpCode(op)
	}
	if !isState(code) && !m.allow(now) {
		s.failOnce(m, &m.warned, ErrRateLimited, "trop de messages", now)
		return
	}
	decoder := decoders[code]
	if decoder == nil {
		s.fail(userID, ErrInvalidMessage, "code d'opération non accepté du client")
		return
	}
	msg := decoder()
	if err := proto.Unmarshal(data, msg); err != nil {
		if isState(code) {
			s.failOnce(m, &m.stateWarned, ErrInvalidMessage, "message illisible", now)
		} else {
			s.fail(userID, ErrInvalidMessage, "message illisible")
		}
		return
	}
	switch msg := msg.(type) {
	case *matchpb.PlayerState:
		s.playerState(m, msg, now)
	case *matchpb.RobotSnapshot:
		if userID != s.host {
			s.failOnce(m, &m.stateWarned, ErrNotHost, "seul l'hôte déplace les robots", now)
		} else {
			s.robotSnapshot(msg, now)
		}
	case *matchpb.CompactRobotSnapshot:
		s.hostRobots(m, msg, now)
	case *matchpb.ClientFrame: // un message 1 suivi d'un message 18 (ADR 0010, point 5)
		if msg.State != nil {
			s.playerState(m, msg.State, now)
		}
		if msg.Robots != nil {
			s.hostRobots(m, msg.Robots, now)
		}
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

// hostRobots applique les robots compacts de m, s'il est l'hôte.
func (s *Squad) hostRobots(m *member, snapshot *matchpb.CompactRobotSnapshot, now time.Time) {
	if m.userID != s.host {
		s.failOnce(m, &m.stateWarned, ErrNotHost, "seul l'hôte déplace les robots", now)
	} else if !s.compactSnapshot(snapshot, now) {
		s.failOnce(m, &m.stateWarned, ErrInvalidMessage, "variation de robot sans pose absolue sur cette connexion", now)
	}
}

// failOnce envoie un MatchError à m au plus une fois par seconde (last : date du précédent).
func (s *Squad) failOnce(m *member, last *time.Time, code, detail string, now time.Time) {
	if now.Sub(*last) >= time.Second {
		*last = now
		s.fail(m.userID, code, detail)
	}
}

// playerState garde la pose, l'arme et la couverture déclarées, et le dernier PlayerState,
// envoyé aux autres dans les ServerFrame avec le siège du joueur et le statut tenu par le
// serveur : un client ne se déclare pas en vie quand il est à terre. Il peut seulement se
// mettre en pause. La position vient de la forme compacte si elle est remplie, sinon de
// position (ADR 0010, point 4).
func (s *Squad) playerState(m *member, state *matchpb.PlayerState, now time.Time) {
	m.moveTo(positionOf(state), now)
	m.weapon = state.GetWeapon().String()
	m.arsenal.switchTo(m.weapon, now)
	m.life.paused = state.GetStatus() == matchpb.PlayerStatus_PAUSED
	m.life.cover = state.GetInCover()
	state.Status, state.Seat = m.life.shownStatus(), m.seat
	m.state, m.stateChanged = state, true
}

// positionOf rend la position d'un PlayerState : position_cm si elle est remplie, sinon
// position (nil sans l'une ni l'autre).
func positionOf(state *matchpb.PlayerState) *matchpb.Vec3 {
	if state.GetPositionCm() != nil {
		return meters(state.GetPositionCm())
	}
	return state.GetPosition()
}

// robotFire retient le tir d'un robot de l'hôte en attendant le DamageReport de sa
// cible, et le relaie à tous les autres joueurs (la cible comprise). La cible est désignée
// par son siège ou par son identifiant ; le relais ne porte que le siège (ADR 0010, point 3
// et amendement).
func (s *Squad) robotFire(userID string, intent *matchpb.RobotFireIntent, now time.Time) {
	r := s.robots[intent.GetRobotId()]
	if intent.GetTargetSeat() != 0 {
		intent.TargetUserId = s.userAt(intent.GetTargetSeat())
	}
	target := s.members[intent.GetTargetUserId()]
	switch {
	case userID != s.host:
		s.fail(userID, ErrNotHost, "seul l'hôte fait tirer les robots")
	case s.phase != matchpb.MatchPhase_ENCOUNTER:
		s.fail(userID, ErrWrongPhase, "aucun groupe en cours")
	case r == nil || r.placedAt.IsZero():
		s.fail(userID, ErrUnknownRobot, "robot inconnu ou pas encore placé")
	case r.destroyed:
		s.fail(userID, ErrRobotDestroyed, "robot détruit")
	case target == nil || !target.connected || target.life == nil || !target.life.canPlay():
		s.fail(userID, ErrNotAlive, "cible absente ou hors jeu")
	case !s.robotMayFire(r, now):
		s.fail(userID, ErrFireRate, "cadence ou temps de visée du robot")
	default:
		s.shotOrder++
		s.shots[shotKey{userID, intent.GetRobotId(), intent.GetShotSeq()}] = robotShot{target: target.userID, muzzle: intent.GetMuzzle(), at: now, order: s.shotOrder}
		s.fired(r, target.seat)
		intent.TargetSeat, intent.TargetUserId = target.seat, ""
		s.send(matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, intent, nil, userID)
	}
}

// fired retient que r vient de tirer sur le siège seat : sa pose, relayée et rendue par
// HostMigration.last_snapshot, passe en Tir, visée à zéro. Un nouvel hôte qui reprend r
// (RobotSystem.Resume) finit alors la rafale et compte sa pause pleine avant de viser à
// nouveau, au lieu de reprendre une visée déjà tirée. La pose de base des variations de
// l'hôte (hostPose) ne change pas : il les calcule depuis ce qu'il a envoyé.
func (s *Squad) fired(r *robot, seat uint32) {
	pose := proto.CloneOf(r.pose)
	pose.State, pose.AimProgress, pose.TargetSeat = matchpb.RobotState_FIRING, 0, seat
	r.pose = pose
}

// pendingShot rend la clé du plus ancien tir en attente du robot robotID, numéroté seq,
// vers userID. DamageReport ne nomme pas l'hôte émetteur : après une migration, un tir de
// l'ancien hôte et un du nouveau peuvent porter le même numéro ; la cible les reçoit
// relayés dans l'ordre et y répond dans cet ordre.
func (s *Squad) pendingShot(userID string, robotID, seq uint32) (shotKey, bool) {
	var best shotKey
	found := false
	for key, shot := range s.shots {
		if key.robot != robotID || key.seq != seq || shot.target != userID {
			continue
		}
		if !found || shot.order < s.shots[best].order {
			best, found = key, true
		}
	}
	return best, found
}

// damageReport applique le tir d'un robot que sa cible déclare non bloqué. Les dégâts
// sont ceux du type du robot ; hors de la portée de son arme, le tir manque.
func (s *Squad) damageReport(m *member, report *matchpb.DamageReport, now time.Time) {
	key, found := s.pendingShot(m.userID, report.GetRobotId(), report.GetShotSeq())
	shot := s.shots[key]
	if !found {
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
		s.broadcast(matchpb.OpCode_OP_CODE_DOWNED_STATE, &matchpb.DownedState{Seat: m.seat, RemainingMs: m.life.remainingMs()})
	}
	s.sendScore(m, now)
}
