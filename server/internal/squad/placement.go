package squad

import (
	"math"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// placement traite le PlacementReport de l'hôte. En SCANNING, la surface jouable fait
// composer le groupe. En ENCOUNTER, il place robots et objets du groupe, ou propose une
// trousse ou une caisse de munitions, admise selon les règles de l'annexe A (une seule à
// la fois, besoin d'un joueur, intervalle entre deux trousses).
func (s *Squad) placement(userID string, report *matchpb.PlacementReport, now time.Time) {
	switch {
	case userID != s.host:
		s.fail(userID, ErrNotHost, "seul l'hôte place les robots")
	case s.phase == matchpb.MatchPhase_SCANNING:
		area := report.GetPlayableAreaM2()
		if !(area > 0) || math.IsInf(float64(area), 0) {
			s.fail(userID, ErrInvalidMessage, "playable_area_m2 doit être fini et strictement positif")
		} else if err := s.compose(area, now); err != nil {
			s.deps.Warn("match %s : composition du groupe : %v", s.id, err)
		}
	case s.phase == matchpb.MatchPhase_ENCOUNTER:
		for _, placed := range report.GetRobots() {
			if r := s.robots[placed.GetRobotId()]; r != nil && !r.destroyed && finite(placed.GetPosition()) {
				pose := &matchpb.CompactRobotPose{RobotId: r.id} // ARRIVING
				if r.pose != nil {
					pose = proto.CloneOf(r.pose)
				}
				pose.Position = compactVec(placed.GetPosition())
				s.moveRobot(r, pose, now)
			}
		}
		if s.placePickups(userID, report.GetPickups(), now) {
			s.broadcast(matchpb.OpCode_OP_CODE_WAVE_STATE, s.waveState(now))
		}
	default:
		s.fail(userID, ErrWrongPhase, "pas de placement dans cette phase")
	}
}

// placePickups place les objets du groupe et juge ceux que l'hôte propose ; vrai si la
// liste des objets a changé.
func (s *Squad) placePickups(userID string, proposed []*matchpb.Pickup, now time.Time) bool {
	changed := false
	for _, item := range proposed {
		if !finite(item.GetPosition()) {
			continue
		}
		if p := s.pickups[item.GetPickupId()]; p != nil {
			p.msg.Position, changed = item.GetPosition(), true
			if p.placedAt.IsZero() {
				p.placedAt = now
			}
		} else if s.admitPickup(item.GetType(), now) {
			s.pickups[item.GetPickupId()] = &pickup{
				msg: &matchpb.Pickup{PickupId: item.GetPickupId(), Type: item.GetType(), Position: item.GetPosition()}, placedAt: now,
			}
			changed = true
		} else {
			s.fail(userID, ErrPlacementRefused, "objet non admis par les règles d'apparition")
		}
	}
	return changed
}

// admitPickup juge une trousse ou une caisse de munitions proposée par l'hôte.
func (s *Squad) admitPickup(kind matchpb.PickupType, now time.Time) bool {
	cfg := s.deps.Config.Pickups
	active := 0
	for _, p := range s.pickups {
		if p.msg.GetType() == kind {
			active++
		}
	}
	need := false
	for _, m := range s.members {
		if !m.connected || m.life == nil || !m.life.canPlay() {
			continue
		}
		switch kind {
		case matchpb.PickupType_MEDKIT:
			need = need || int(m.life.points()) < cfg.Medkit.HealthBelow
		case matchpb.PickupType_AMMO_CRATE:
			need = need || m.arsenal.reserveFraction(m.weapon) < cfg.AmmoCrate.ReserveFractionBelow
		}
	}
	switch kind {
	case matchpb.PickupType_MEDKIT:
		ok := need && active < cfg.Medkit.MaxActive &&
			(s.lastMedkit.IsZero() || now.Sub(s.lastMedkit).Seconds() >= cfg.Medkit.MinIntervalS)
		if ok {
			s.lastMedkit = now
		}
		return ok
	case matchpb.PickupType_AMMO_CRATE:
		return need && active < cfg.AmmoCrate.MaxActive
	}
	return false // une caisse d'arme ne vient que de la composition
}

func finite(v *matchpb.Vec3) bool {
	if v == nil {
		return false
	}
	for _, c := range []float32{v.X, v.Y, v.Z} {
		if math.IsNaN(float64(c)) || math.IsInf(float64(c), 0) {
			return false
		}
	}
	return true
}
