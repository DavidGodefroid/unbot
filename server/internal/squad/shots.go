package squad

import (
	"math"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// Tolérances de distance d'un ShotClaim (réseau et corps des robots, pas des réglages) :
//   - originToleranceM : écart entre l'origine déclarée du tir et la dernière position
//     connue du tireur (PlayerState à 10 Hz, 200 ms de latence) ;
//   - distanceToleranceM : écart entre la distance déclarée du point touché et la
//     distance du tireur à la position du robot (pieds du robot au sol, point touché à
//     2,1 m de haut au plus, déplacement pendant la latence).
const (
	originToleranceM   = 1.5
	distanceToleranceM = 3.0
)

// shotClaim juge un tir déclaré : tireur en jeu, phase de combat, numéro de tir croissant,
// robot placé et vivant, distance et direction plausibles, arme disponible, cadence,
// changement d'arme et munitions (arsenal). Un tir refusé n'a aucun effet (ADR 0008,
// point 1). Admis, il retire au robot les dégâts de Game.Core (baisse avec la distance,
// point faible) ; un robot encore dans son effet d'arrivée est invulnérable.
func (s *Squad) shotClaim(m *member, claim *matchpb.ShotClaim, now time.Time) {
	r := s.robots[claim.GetRobotId()]
	code, detail := "", ""
	switch {
	case !m.life.canPlay():
		code, detail = ErrNotAlive, "le tireur n'est pas en jeu"
	case s.phase != matchpb.MatchPhase_ENCOUNTER:
		code, detail = ErrWrongPhase, "aucun groupe en cours"
	case m.shot && claim.GetShotSeq() <= m.lastShotSeq:
		code, detail = ErrDuplicateShot, "numéro de tir déjà vu"
	case r == nil || r.placedAt.IsZero() || r.pos == nil:
		code, detail = ErrUnknownRobot, "robot inconnu ou pas encore placé"
	case r.destroyed:
		code, detail = ErrRobotDestroyed, "robot déjà détruit"
	case !s.plausible(m, r, claim):
		code, detail = ErrImplausible, "origine, distance ou direction du tir invraisemblable"
	default:
		code, detail = m.arsenal.fire(claim.GetWeapon().String(), now), "tir refusé par l'arsenal"
	}
	if code != "" {
		s.fail(m.userID, code, detail)
		return
	}
	m.lastShotSeq, m.shot = claim.GetShotSeq(), true
	if now.Sub(r.placedAt).Seconds() < s.deps.Config.Robots.Arrival.InvulnerableS {
		return
	}
	weapon := s.deps.Config.Weapons.Weapons[claim.GetWeapon().String()]
	r.health = max(0, r.health-shotDamage(s.deps.Config.Weapons, weapon, claim.GetDistance(), claim.GetWeakPoint()))
	s.broadcast(matchpb.OpCode_OP_CODE_ROBOT_DAMAGED, &matchpb.RobotDamaged{RobotId: r.id, Health: int32(r.health), ByUserId: m.userID, BySeat: m.seat}) //nolint:gosec // vie bornée par robots.json
	if r.health == 0 {
		s.kill(m, r, now)
	}
}

func (s *Squad) plausible(m *member, r *robot, claim *matchpb.ShotClaim) bool {
	d := float64(claim.GetDistance())
	origin := claim.GetOrigin()
	if !finite(origin) || !finite(claim.GetDirection()) || !(d >= 0) || d > s.deps.Config.Weapons.MaxShotDistanceM {
		return false
	}
	if m.pos != nil && distance(origin, m.pos) > originToleranceM {
		return false
	}
	return math.Abs(distance(origin, r.pos)-d) <= distanceToleranceM && s.aimed(origin, claim.GetDirection(), r)
}

// kill détruit le robot : points au tireur, multipliés par sa série ; part d'assistance
// à chaque autre joueur connecté et en jeu (Game.Core : un joueur hors jeu ne reçoit rien).
func (s *Squad) kill(shooter *member, r *robot, now time.Time) {
	r.destroyed = true
	if r.pose != nil {
		r.pose.State, r.changed = matchpb.RobotState_DESTROYED, true
	}
	points := shooter.streak.RegisterKill(s.deps.Rules, r.kind)
	s.addXP(shooter, points)
	s.record(shooter.userID, encounter.SquadEvent{Kind: encounter.SquadKill, RobotType: r.kind})
	confirmed := &matchpb.KillConfirmed{RobotId: r.id, ByUserId: shooter.userID, BySeat: shooter.seat, Points: int32(points)} //nolint:gosec // borné par KillPoints
	var assisted []*member
	for _, id := range s.order {
		m := s.members[id]
		if id == shooter.userID || !m.connected || m.life == nil || !m.life.canPlay() {
			continue
		}
		s.addXP(m, m.streak.RegisterAssist(s.deps.Rules, points))
		s.record(id, encounter.SquadEvent{Kind: encounter.SquadAssist, ShooterPoints: points})
		confirmed.AssistUserIds = append(confirmed.AssistUserIds, id)
		confirmed.AssistSeats = append(confirmed.AssistSeats, m.seat)
		assisted = append(assisted, m)
	}
	s.broadcast(matchpb.OpCode_OP_CODE_KILL_CONFIRMED, confirmed)
	s.sendScore(shooter, now)
	for _, m := range assisted {
		s.sendScore(m, now)
	}
}

// addXP crédite l'expérience de points marqués ; une arme débloquée sert tout de suite.
func (s *Squad) addXP(m *member, points int) {
	m.xp = score.AddXP(m.xp, s.deps.Rules.XP(points))
	m.arsenal.unlock(s.deps.Table.UnlockedWeapons(s.level(m)))
}

// pickupClaim donne l'objet au premier joueur en jeu qui le réclame à portée : un seul
// gagnant. Une trousse rend la vie, une caisse de munitions remplit les réserves, une
// caisse d'arme prête son arme jusqu'à la mort. Un objet sans effet n'est pas consommé.
func (s *Squad) pickupClaim(m *member, claim *matchpb.PickupClaim, now time.Time) {
	p := s.pickups[claim.GetPickupId()]
	cfg := s.deps.Config.Pickups
	switch {
	case !m.life.canPlay():
		s.fail(m.userID, ErrNotAlive, "le joueur n'est pas en jeu")
		return
	case p == nil || p.placedAt.IsZero():
		s.fail(m.userID, ErrUnknownPickup, "objet inconnu ou déjà ramassé")
		return
	case m.pos == nil || horizontal(m.pos, p.msg.GetPosition()) > cfg.PickupRadiusM+originToleranceM:
		s.fail(m.userID, ErrPickupTooFar, "objet hors de portée")
		return
	}
	weapon := p.msg.GetWeapon().String()
	consumed := false
	switch p.msg.GetType() {
	case matchpb.PickupType_MEDKIT:
		consumed = m.life.heal(cfg.Medkit.HealFraction)
	case matchpb.PickupType_AMMO_CRATE:
		consumed = m.arsenal.addAmmoCrate()
	case matchpb.PickupType_WEAPON_CRATE:
		if consumed = m.arsenal.loan(weapon, cfg.WeaponCrate.LoanAmmo[weapon]); consumed {
			s.record(m.userID, encounter.SquadEvent{Kind: encounter.SquadLoan, Weapon: weapon})
		}
	}
	if !consumed {
		s.fail(m.userID, ErrPickupRefused, "objet sans effet pour ce joueur")
		return
	}
	delete(s.pickups, claim.GetPickupId())
	s.broadcast(matchpb.OpCode_OP_CODE_PICKUP_GRANTED, &matchpb.PickupGranted{PickupId: claim.GetPickupId(), UserId: m.userID, Seat: m.seat})
	s.sendScore(m, now)
}

func distance(a, b *matchpb.Vec3) float64 {
	dx, dy, dz := float64(a.X)-float64(b.X), float64(a.Y)-float64(b.Y), float64(a.Z)-float64(b.Z)
	return math.Sqrt(dx*dx + dy*dy + dz*dz)
}
