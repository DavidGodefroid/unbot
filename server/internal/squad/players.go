package squad

import (
	"cmp"
	"math"
	"slices"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// Cadences des messages du serveur (docs/spec.md, section 5).
const (
	downedInterval = 200 * time.Millisecond // DownedState à 5 Hz pendant une mise à terre
	regenInterval  = time.Second            // ScoreUpdate au plus une fois par seconde pendant la régénération
)

// stepPlayers avance la vie de chaque joueur : régénération, relève, fin du temps à terre,
// fin de la récupération. La relève se calcule depuis les positions des PlayerState :
// coéquipier en jeu et connecté le plus proche, distance horizontale.
func (s *Squad) stepPlayers(dt float64, now time.Time) {
	// Demi-pas de tolérance : trois pas de 1/15 s font 199,99… ms.
	downedTick := now.Sub(s.lastDowned) >= downedInterval-time.Second/(2*TickRate)
	if downedTick {
		s.lastDowned = now
	}
	for _, id := range s.order {
		m := s.members[id]
		if m.life == nil {
			continue
		}
		reviver, distance := s.nearestTeammate(m)
		events := m.life.tick(dt, distance)
		for _, event := range events {
			switch event {
			case eventRevived:
				s.broadcast(matchpb.OpCode_OP_CODE_DOWNED_STATE, &matchpb.DownedState{
					UserId: id, Seat: m.seat, ReviverUserId: reviver, ReviverSeat: s.seatOf(reviver), ReviveProgress: 1,
				})
			case eventDied:
				// Mort sans relève : la série se termine, les armes prêtées sont perdues.
				s.record(id, encounter.SquadEvent{Kind: encounter.SquadDied})
				m.streak = score.Streak{}
				m.arsenal.onDeath()
				s.broadcast(matchpb.OpCode_OP_CODE_DOWNED_STATE, &matchpb.DownedState{UserId: id, Seat: m.seat})
			}
		}
		switch {
		case len(events) > 0:
			s.sendScore(m, now)
		case m.life.points() != m.shownHealth && now.Sub(m.lastScore) >= regenInterval:
			s.sendScore(m, now)
		case downedTick && m.life.status == matchpb.PlayerStatus_DOWNED:
			progress := float32(m.life.reviveProgress / s.deps.Config.Player.Revive.HoldS)
			if progress == 0 {
				reviver = ""
			}
			s.broadcast(matchpb.OpCode_OP_CODE_DOWNED_STATE, &matchpb.DownedState{
				UserId: id, Seat: m.seat, RemainingMs: m.life.remainingMs(), ReviverUserId: reviver, ReviverSeat: s.seatOf(reviver), ReviveProgress: progress,
			})
		}
	}
	// Mise à terre résolue d'un joueur qui n'a plus de place : il quitte l'escouade.
	for _, id := range slices.Clone(s.order) {
		if m := s.members[id]; m.departed && m.life.status != matchpb.PlayerStatus_DOWNED {
			s.remove(id)
		}
	}
}

// nearestTeammate rend le coéquipier connecté et en jeu le plus proche de m, et sa
// distance horizontale (+Inf sans coéquipier ou sans position connue).
func (s *Squad) nearestTeammate(m *member) (string, float64) {
	best, distance := "", math.Inf(1)
	if m.pos == nil {
		return best, distance
	}
	for _, id := range s.order {
		other := s.members[id]
		if id == m.userID || !other.connected || other.life == nil || !other.life.canPlay() || other.pos == nil {
			continue
		}
		if d := horizontal(other.pos, m.pos); d < distance {
			best, distance = id, d
		}
	}
	return best, distance
}

func horizontal(a, b *matchpb.Vec3) float64 {
	return math.Hypot(float64(a.X)-float64(b.X), float64(a.Z)-float64(b.Z))
}

func sortedKeys[K cmp.Ordered, V any](m map[K]V) []K {
	keys := make([]K, 0, len(m))
	for key := range m {
		keys = append(keys, key)
	}
	slices.Sort(keys)
	return keys
}
