package squad

import (
	"math"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// Tolérances de vraisemblance de l'ADR 0008, point 11 (réseau et suivi AR, pas des
// réglages de jeu) :
//   - maxSpeedMps : vitesse d'un joueur qui court, téléphone en main ;
//   - poseToleranceM : dérive du suivi AR et gigue réseau entre deux PlayerState ;
//   - aimToleranceDeg : écart angulaire entre la direction du tir et le robot visé, en plus
//     du demi-angle sous lequel le tireur voit le corps du robot ;
//   - robotDriftM : déplacement d'un robot pendant la latence, ajouté à son corps.
const (
	maxSpeedMps     = 7.0
	poseToleranceM  = 2.0
	aimToleranceDeg = 10.0
	robotDriftM     = 1.0
)

// moveTo retient la position déclarée par un PlayerState si elle est vraisemblable depuis
// la dernière retenue ; sinon la dernière plausible reste celle des contrôles de distance.
func (m *member) moveTo(pos *matchpb.Vec3, now time.Time) {
	if !finite(pos) {
		return
	}
	if m.pos == nil || distance(pos, m.pos) <= maxSpeedMps*now.Sub(m.posAt).Seconds()+poseToleranceM {
		m.pos, m.posAt = pos, now
	}
}

// aimed dit si direction, depuis origin, pointe vers le robot r, à la tolérance près.
func (s *Squad) aimed(origin, direction *matchpb.Vec3, r *robot) bool {
	body := s.deps.Config.Robots.Robots[r.kind].Body
	half := float32(body.HeightM / 2)
	to := &matchpb.Vec3{X: r.pos.X - origin.X, Y: r.pos.Y + half - origin.Y, Z: r.pos.Z - origin.Z}
	zero := &matchpb.Vec3{}
	d, n := distance(to, zero), distance(direction, zero)
	if n == 0 || d == 0 {
		return n != 0
	}
	cos := (float64(to.X)*float64(direction.X) + float64(to.Y)*float64(direction.Y) + float64(to.Z)*float64(direction.Z)) / (d * n)
	angle := math.Acos(math.Max(-1, math.Min(1, cos))) * 180 / math.Pi
	return angle <= aimToleranceDeg+math.Atan2(float64(half)+body.RadiusM+robotDriftM, d)*180/math.Pi
}

// robotMayFire applique la cadence et le temps de visée de robots.json à un tir de r reçu à
// now : une rafale de shots_per_burst balles espacées de burst_interval_s, puis
// shot_cooldown_s et un nouveau temps de visée avant la suivante ; le premier tir attend le
// temps de visée après le placement. La tolérance réseau est celle des tirs des joueurs.
func (s *Squad) robotMayFire(r *robot, now time.Time) bool {
	cfg, burst := s.deps.Config.Robots.Robots[r.kind], s.deps.Config.Robots.BurstIntervalS
	inBurst := r.burstShots > 0 && r.burstShots < cfg.ShotsPerBurst &&
		now.Sub(r.burstStart).Seconds() <= float64(cfg.ShotsPerBurst-1)*burst+jitterS
	ready := r.placedAt
	if !r.lastShot.IsZero() {
		ready = r.lastShot.Add(time.Duration(cfg.ShotCooldownS * float64(time.Second)))
	}
	switch {
	case inBurst:
		r.burstShots++
	case now.Sub(ready).Seconds() >= cfg.AimTimeS-jitterS:
		r.burstStart, r.burstShots = now, 1
	default:
		return false
	}
	r.lastShot = now
	return true
}
