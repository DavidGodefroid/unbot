//go:build integration

package itest

import (
	"fmt"
	"math"
	"sort"
	"sync/atomic"
	"testing"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// budgetKbps est le budget réseau d'un client (docs/spec.md, section 5 ; ADR 0008, point 9).
const budgetKbps = 20.0

// eventProfile est un profil d'événements de l'ADR 0010 (« Mesures »).
type eventProfile struct {
	name string
	// hitsPerPlayer : ShotClaim par seconde et par joueur. Un ShotClaim déclare une touche :
	// « 4,5 tirs par seconde, une touche sur deux » en donne 2,25 (9 RobotDamaged/s).
	hitsPerPlayer float64
	robotShots    float64 // RobotFireIntent par seconde pour l'escouade
	unblocked     bool    // un tir de robot sur deux non bloqué (Éclaireurs et Soldats)
	// minDuration : durée minimale de la mesure, qui ne compte que les groupes en cours (de la
	// pose des robots au dernier détruit), au plus 60 s. ADR 0010, amendement : le profil
	// soutenu se mesure sur la durée où des robots restent en vie, au moins 15 s. Ses 9
	// touches/s (un kill pour dix touches) détruisent un groupe de 12 robots en 12 à 17 s
	// selon la composition tirée : il enchaîne donc les groupes, chacun joué comme le
	// premier, entractes exclus, jusqu'à 20 s au moins, sans changer les cadences.
	minDuration time.Duration
}

var (
	lightProfile     = eventProfile{name: "léger", hitsPerPlayer: 0.25, robotShots: 1, minDuration: 59 * time.Second}
	sustainedProfile = eventProfile{name: "soutenu", hitsPerPlayer: 2.25, robotShots: 4, unblocked: true, minDuration: 20 * time.Second}
)

const (
	ringM       = 35.0 // robots sur un cercle de 35 m : au-delà de 30 m, une balle de pistolet fait 10
	pistolDmg   = 10
	stepTicks   = 30 // pas de simulation du client par seconde (ADR 0010, point 7)
	fullEvery   = 5 * time.Second
	sendEvery   = 100 * time.Millisecond
	phaseOffset = 23 * time.Millisecond
)

// robotCycle est l'intervalle minimal entre deux tirs d'un robot (shot_cooldown_s plus
// aim_time_s de robots.json), avec une marge.
var robotCycle = map[matchpb.RobotType]float64{matchpb.RobotType_SCOUT: 3.7, matchpb.RobotType_SOLDIER: 4.0, matchpb.RobotType_BRUTE: 2.8, matchpb.RobotType_MARKSMAN: 7.0}

// hostRobot est un robot tel que l'hôte le simule (annexe A) : six se déplacent jusqu'à
// 2,4 m/s sans viser, deux visent immobiles, quatre restent à couvert.
type hostRobot struct {
	spawn            *matchpb.RobotSpawn
	i                int
	health           int
	dead             *matchpb.CompactRobotPose // pose figée à la destruction
	lastShot, placed time.Time
	burst            int
}

func (r *hostRobot) pose(at float64) *matchpb.CompactRobotPose {
	if r.dead != nil {
		return r.dead
	}
	angle := float64(r.i) * 2 * math.Pi / 12
	pose := &matchpb.CompactRobotPose{RobotId: r.spawn.RobotId, State: matchpb.RobotState_IN_COVER, TargetSeat: uint32(r.i%4 + 1)} //nolint:gosec // petit entier
	switch {
	case r.i < 6:
		angle += (1.2 + 0.24*float64(r.i)) * at / ringM
		pose.State = matchpb.RobotState_ADVANCING
	case r.i < 8:
		pose.State, pose.AimProgress = matchpb.RobotState_AIMING, uint32(math.Mod(at, 2)/2*255)
	}
	pose.Position = &matchpb.CompactVec3{XCm: int32(math.Round(ringM * 100 * math.Cos(angle))), ZCm: int32(math.Round(ringM * 100 * math.Sin(angle)))}
	pose.YawCdeg = cdeg(angle*180/math.Pi + 90)
	return pose
}

// cdeg rend un angle en centièmes de degré, ramené dans [-180°, 180°[.
func cdeg(deg float64) int32 {
	return int32(math.Round((math.Mod(math.Mod(deg+180, 360)+360, 360) - 180) * 100))
}

func meters(c *matchpb.CompactVec3) *matchpb.Vec3 {
	return &matchpb.Vec3{X: float32(c.XCm) / 100, Y: float32(c.YCm) / 100, Z: float32(c.ZCm) / 100}
}

// playerPose rend la pose compacte du joueur i à l'instant at : il marche autour de sa
// place à 1,2 m/s et tourne la tête à 70 °/s.
func playerPose(i int, home *matchpb.Vec3, at float64) *matchpb.PlayerState {
	phase := 1.5*at + float64(i)
	return &matchpb.PlayerState{
		Tick:       uint32(at * stepTicks),
		PositionCm: &matchpb.CompactVec3{XCm: int32(math.Round(float64(home.X)*100 + 80*math.Cos(phase))), YCm: int32(150 + math.Round(3*math.Sin(3*phase))), ZCm: int32(math.Round(float64(home.Z)*100 + 80*math.Sin(phase)))},
		YawCdeg:    cdeg(70*at + 90*float64(i)), PitchCdeg: int32(math.Round(500 * math.Sin(at))),
		InCover: (int(at/2.5)+i)%2 == 0,
	}
}

// robotDeltaOf rend la variation de base à pose, calculée par le client de test.
func robotDeltaOf(base, pose *matchpb.CompactRobotPose) *matchpb.RobotDelta {
	d := &matchpb.RobotDelta{RobotId: pose.RobotId, DxCm: pose.Position.XCm - base.Position.XCm, DyCm: pose.Position.YCm - base.Position.YCm,
		DzCm: pose.Position.ZCm - base.Position.ZCm, DyawCdeg: pose.YawCdeg - base.YawCdeg}
	if pose.State != base.State {
		d.State = &pose.State
	}
	if pose.TargetSeat != base.TargetSeat {
		d.TargetSeat = &pose.TargetSeat
	}
	if pose.AimProgress != base.AimProgress {
		d.AimProgress = &pose.AimProgress
	}
	return d
}

// view reconstruit les coéquipiers et les robots à partir des ServerFrame, comme un client.
type view struct {
	seats  map[uint32]*matchpb.PlayerState
	robots map[uint32]*matchpb.CompactRobotPose
}

func (v *view) apply(t *testing.T, f *matchpb.ServerFrame) {
	for _, p := range f.Players {
		v.seats[p.Seat] = proto.CloneOf(p)
	}
	for _, d := range f.PlayerDeltas {
		p := v.seats[d.Seat]
		if p.GetPositionCm() == nil {
			t.Fatalf("variation du siège %d sans base", d.Seat)
		}
		p.Tick += d.Dtick
		p.PositionCm = &matchpb.CompactVec3{XCm: p.PositionCm.XCm + d.DxCm, YCm: p.PositionCm.YCm + d.DyCm, ZCm: p.PositionCm.ZCm + d.DzCm}
		p.YawCdeg, p.PitchCdeg = p.YawCdeg+d.DyawCdeg, p.PitchCdeg+d.DpitchCdeg
		if d.Weapon != nil {
			p.Weapon = *d.Weapon
		}
		if d.Status != nil {
			p.Status = *d.Status
		}
		if d.InCover != nil {
			p.InCover = *d.InCover
		}
	}
	for _, r := range f.Robots.GetRobots() {
		v.robots[r.RobotId] = proto.CloneOf(r)
	}
	for _, d := range f.Robots.GetDeltas() {
		r := v.robots[d.RobotId]
		if r == nil {
			t.Fatalf("variation du robot %d sans base", d.RobotId)
		}
		r.Position = &matchpb.CompactVec3{XCm: r.Position.XCm + d.DxCm, YCm: r.Position.YCm + d.DyCm, ZCm: r.Position.ZCm + d.DzCm}
		r.YawCdeg += d.DyawCdeg
		if d.State != nil {
			r.State = *d.State
		}
		if d.TargetSeat != nil {
			r.TargetSeat = *d.TargetSeat
		}
		if d.AimProgress != nil {
			r.AimProgress = *d.AimProgress
		}
	}
}

// sample est un échantillon d'un flux : heure de l'émetteur (tick) et heure d'arrivée.
type sample struct{ sent, arrived float64 }

// extrapolated rend la part des images de rendu à 60 Hz pour lesquelles, avec un retard
// d'interpolation de delay, l'échantillon suivant n'est pas encore arrivé ; l'horloge de
// l'émetteur est estimée par le minimum de (arrivée - émission), comme RemoteClock.
func extrapolated(samples []sample, delay float64) float64 {
	if len(samples) < 10 {
		return 0
	}
	sort.Slice(samples, func(a, b int) bool { return samples[a].arrived < samples[b].arrived })
	offset := math.Inf(1)
	for _, s := range samples {
		offset = math.Min(offset, s.arrived-s.sent)
	}
	late, frames, k, newest := 0, 0, 0, math.Inf(-1)
	for r := samples[0].arrived + 1; r < samples[len(samples)-1].arrived; r += 1.0 / 60 {
		for ; k < len(samples) && samples[k].arrived <= r; k++ {
			newest = math.Max(newest, samples[k].sent)
		}
		frames++
		if newest < r-offset-delay {
			late++
		}
	}
	return float64(late) / float64(frames)
}

// Critère des ADR 0008 (point 9) et 0010 (point 10) : 4 joueurs, 12 robots dont 6 bougent
// selon l'annexe A, clients en Protobuf qui envoient ClientFrame à 10 Hz avec variations ;
// charge utile WebSocket reçue et envoyée par client sous 20 kbit/s, pour les deux profils.
func TestSquadBandwidthEndToEnd(t *testing.T) {
	t.Parallel()
	for _, profile := range []eventProfile{lightProfile, sustainedProfile} {
		t.Run(profile.name, func(t *testing.T) {
			t.Parallel() // deux escouades : le profil soutenu attend un entracte de 20 à 40 s
			measureBandwidth(t, profile)
		})
	}
}

// window est une période mesurée : un groupe, de la pose de ses robots à son dernier robot
// détruit ou à la fin des 60 s. Les entractes n'en font pas partie.
type window struct{ from, to time.Time }

// bench joue l'escouade de mesure : les poses et les tirs des quatre clients, groupe après
// groupe. Les poses suivent une seule horloge, origin, pour que les ticks ne reculent jamais.
type bench struct {
	t                   *testing.T
	profile             eventProfile
	matchID             string
	players             []*squadPlayer
	seats               map[string]uint32
	homes               []*matchpb.Vec3
	origin              time.Time
	lastSent            []*matchpb.PlayerState
	nextFrame, nextShot []time.Time
	shots, hits         []int // tirs de chaque joueur dans le groupe ; tirs de robots visant chaque joueur
	target              int
	robotSeq            uint32
	// Groupe en cours.
	robots   []*hostRobot
	hostSent map[uint32]*matchpb.CompactRobotPose
	killed   map[uint32]bool
	read     int
	spawned  map[uint32][]uint32 // robots de chaque groupe
}

func (b *bench) clock(now time.Time) float64 { return now.Sub(b.origin).Seconds() + 10 } // ticks après ceux de openSquad

// anchor recale les ClientFrame à 10 Hz sur from, en phase décalée d'un joueur à l'autre,
// pour qu'une attente ne se rattrape pas par une rafale de trames.
func (b *bench) anchor(from time.Time) {
	for i := range b.players {
		b.nextFrame[i] = from.Add(time.Duration(i) * phaseOffset)
	}
}

// sendFrames envoie les ClientFrame dus. Avec nextFull, l'hôte y joint ses robots
// (tous toutes les 5 s, sinon les variations) ; sans, sa pose seule (entracte).
func (b *bench) sendFrames(now time.Time, nextFull *time.Time) {
	at := b.clock(now)
	for i, p := range b.players {
		if now.Before(b.nextFrame[i]) {
			continue
		}
		b.nextFrame[i] = b.nextFrame[i].Add(sendEvery)
		state := playerPose(i, b.homes[i], at)
		p.pos, b.lastSent[i] = meters(state.PositionCm), state
		frame := &matchpb.ClientFrame{State: state}
		if i == 0 && nextFull != nil {
			snapshot := &matchpb.CompactRobotSnapshot{Tick: state.Tick}
			full := !now.Before(*nextFull)
			if full {
				*nextFull, snapshot.Full = nextFull.Add(fullEvery), true
			}
			for _, r := range b.robots {
				pose := r.pose(at)
				switch base := b.hostSent[pose.RobotId]; {
				case full:
					snapshot.Robots = append(snapshot.Robots, pose)
				case !proto.Equal(base, pose):
					snapshot.Deltas = append(snapshot.Deltas, robotDeltaOf(base, pose))
				}
				b.hostSent[pose.RobotId] = proto.CloneOf(pose)
			}
			frame.Robots = snapshot
		}
		if err := p.rt.SendMode(b.matchID, int64(matchpb.OpCode_OP_CODE_CLIENT_FRAME), frame, false); err != nil {
			b.t.Fatal(err)
		}
	}
}

// waveIn rend le dernier WaveState du groupe number dans la phase donnée, nil sinon.
func waveIn(t *testing.T, p *squadPlayer, phase matchpb.MatchPhase, number uint32) *matchpb.WaveState {
	if w := lastWave(t, p, phase); w.GetWave() == number {
		return w
	}
	return nil
}

// idle joue l'entracte (20 à 40 s, spawn.json) jusqu'au scan du groupe number : poses
// seules, rien n'est mesuré.
func (b *bench) idle(number uint32) {
	b.anchor(time.Now())
	deadline, check := time.Now().Add(time.Minute), time.Now()
	for now := time.Now(); ; now = time.Now() {
		b.sendFrames(now, nil)
		if !now.Before(check) {
			if waveIn(b.t, b.players[0], matchpb.MatchPhase_SCANNING, number) != nil {
				return
			}
			check = now.Add(200 * time.Millisecond)
		}
		if now.After(deadline) {
			b.t.Fatalf("profil %s : pas de scan du groupe %d une minute après l'entracte", b.profile.name, number)
		}
		time.Sleep(5 * time.Millisecond)
	}
}

// place envoie la surface de l'hôte, attend la composition du groupe number et place ses
// robots sur le cercle.
func (b *bench) place(number uint32) {
	host := b.players[0]
	host.send(b.t, b.matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 200})
	var wave *matchpb.WaveState
	await(b.t, "composition du groupe", func() bool { wave = waveIn(b.t, host, matchpb.MatchPhase_ENCOUNTER, number); return wave != nil })
	if len(wave.Spawns) != 12 {
		b.t.Fatalf("groupe %d : %d robots, 12 attendus", number, len(wave.Spawns))
	}
	health := map[matchpb.RobotType]int{matchpb.RobotType_SCOUT: 40, matchpb.RobotType_SOLDIER: 100, matchpb.RobotType_BRUTE: 250, matchpb.RobotType_MARKSMAN: 80}
	b.robots, b.hostSent, b.killed = make([]*hostRobot, 12), map[uint32]*matchpb.CompactRobotPose{}, map[uint32]bool{}
	report, placed := &matchpb.PlacementReport{}, time.Now()
	for i, s := range wave.Spawns {
		b.robots[i] = &hostRobot{spawn: s, i: i, health: health[s.Type], placed: placed}
		report.Robots = append(report.Robots, &matchpb.RobotPlacement{RobotId: s.RobotId, Position: meters(b.robots[i].pose(0).Position)})
	}
	for _, s := range wave.Spawns {
		b.spawned[number] = append(b.spawned[number], s.RobotId)
	}
	b.read = len(host.rt.Received()) // les KillConfirmed des groupes précédents sont lus
	host.send(b.t, b.matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, report)
}

// alive dit s'il reste un robot du groupe en vie. Fin du groupe : le dernier KillConfirmed
// reçu par l'hôte, et non la vie que les clients décomptent : un tir refusé par le serveur
// la fausserait (issue #20).
func (b *bench) alive() bool {
	data := b.players[0].rt.Received()
	for _, d := range data[b.read:] {
		f := &matchpb.ServerFrame{}
		if d.GetOpCode() == int64(matchpb.OpCode_OP_CODE_SERVER_FRAME) && proto.Unmarshal(d.GetData(), f) == nil {
			for _, k := range f.Kills {
				b.killed[k.RobotId] = true
			}
		}
	}
	b.read = len(data)
	return len(b.killed) < len(b.robots)
}

// play joue le groupe en cours de from jusqu'à end ou au dernier robot détruit. Chaque
// groupe est joué comme le premier : mêmes cadences, mêmes délais depuis from.
func (b *bench) play(from, end time.Time) {
	t, profile, host, players, robots, matchID, seats := b.t, b.profile, b.players[0], b.players, b.robots, b.matchID, b.seats
	nextShot, shots, hits, target, robotSeq, alive, sendFrames := b.nextShot, b.shots, b.hits, b.target, b.robotSeq, b.alive, b.sendFrames
	defer func() { b.target, b.robotSeq = target, robotSeq }()
	b.anchor(from)
	for i := range players {
		// Après l'arrivée des robots (invulnérables 0,5 s), en phase décalée d'un joueur à l'autre.
		nextShot[i], shots[i] = from.Add(time.Second+time.Duration(float64(i)/profile.hitsPerPlayer/4*float64(time.Second))), 0
	}
	nextFull, nextRobotShot := from, from.Add(500*time.Millisecond)
	type pendingReport struct {
		at  time.Time
		to  *squadPlayer
		msg *matchpb.DamageReport
	}
	var pending []pendingReport
	for now := time.Now(); now.Before(end) && alive(); now = time.Now() {
		at := b.clock(now)
		sendFrames(now, &nextFull)
		for i, p := range players { // touches au pistolet, robot le plus résistant, 10 points
			if now.Before(nextShot[i]) {
				continue
			}
			nextShot[i] = nextShot[i].Add(time.Duration(float64(time.Second) / profile.hitsPerPlayer))
			if shots[i]++; shots[i]%12 == 0 {
				nextShot[i] = nextShot[i].Add(time.Second) // chargeur vide : pause du rechargement
			}
			var best *hostRobot
			for _, r := range robots {
				if r.health > 0 && (best == nil || r.health > best.health) {
					best = r
				}
			}
			if best == nil {
				continue
			}
			pose := meters(best.pose(at).Position)
			p.shootAt(t, matchID, best.spawn.RobotId, matchpb.WeaponId_PISTOL, pose, toward(p.pos, pose))
			if best.health -= pistolDmg; best.health <= 0 {
				dead := best.pose(at)
				dead.State = matchpb.RobotState_DESTROYED
				best.dead = dead
			}
		}
		if !now.Before(nextRobotShot) { // tirs de robots, à la cadence de robots.json
			nextRobotShot = nextRobotShot.Add(time.Duration(float64(time.Second) / profile.robotShots))
			var shooter *hostRobot
			for k := range 2 * len(robots) { // d'abord une rafale en cours, puis un robot prêt
				r := robots[(int(robotSeq)+k)%len(robots)]
				ready := r.lastShot.IsZero() && now.Sub(r.placed).Seconds() > 2.5 || !r.lastShot.IsZero() && now.Sub(r.lastShot).Seconds() > robotCycle[r.spawn.Type]
				if r.health > 0 && (r.burst > 0 || (k >= len(robots) && ready)) {
					shooter = r
					break
				}
			}
			if shooter != nil {
				robotSeq++
				if shooter.burst > 0 {
					shooter.burst--
				} else if shooter.spawn.Type == matchpb.RobotType_SOLDIER && profile.robotShots > 1 {
					shooter.burst = 2 // rafale de trois balles
				}
				shooter.lastShot = now
				victim := target % 4
				target++
				muzzle := meters(shooter.pose(at).Position)
				host.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{
					RobotId: shooter.spawn.RobotId, TargetSeat: seats[players[victim].id()], Muzzle: muzzle, ShotSeq: robotSeq,
				})
				// Un tir sur deux non bloqué pour chaque cible. Compté sur robotSeq, qui avance
				// avec la cible, il mettait tous les tirs non bloqués sur les joueurs 0 et 2,
				// mis à terre avant la fin du profil (tirs refusés, NOT_ALIVE).
				hits[victim]++
				blocked := !profile.unblocked || hits[victim]%2 == 0 || (shooter.spawn.Type != matchpb.RobotType_SCOUT && shooter.spawn.Type != matchpb.RobotType_SOLDIER)
				pending = append(pending, pendingReport{at: now.Add(200 * time.Millisecond), to: players[victim], msg: &matchpb.DamageReport{RobotId: shooter.spawn.RobotId, ShotSeq: robotSeq, Blocked: blocked}})
			}
		}
		for len(pending) > 0 && !now.Before(pending[0].at) {
			pending[0].to.send(t, matchID, matchpb.OpCode_OP_CODE_DAMAGE_REPORT, pending[0].msg)
			pending = pending[1:]
		}
		time.Sleep(5 * time.Millisecond)
	}
}

// benchRuns numérote les escouades de mesure.
var benchRuns atomic.Int32

func measureBandwidth(t *testing.T, profile eventProfile) {
	// Niveau 10 : la composition la plus résistante (1 120 points de vie), pour que chaque
	// groupe du profil soutenu dure le plus longtemps possible.
	// Comptes neufs à chaque passage : avec -count, ceux du passage précédent sont encore
	// dans leur escouade.
	label := fmt.Sprintf("bandwidth-%s-%d", profile.name, benchRuns.Add(1))
	matchID, players := openSquadWith(t, label, func(i int, s *Session) {
		if i == 0 {
			seedState(t, s.UserID, 13500, 0, 0, 0)
		}
	})
	n := len(players)
	b := &bench{t: t, profile: profile, matchID: matchID, players: players, seats: map[string]uint32{}, homes: make([]*matchpb.Vec3, n),
		lastSent: make([]*matchpb.PlayerState, n), nextFrame: make([]time.Time, n), nextShot: make([]time.Time, n), shots: make([]int, n), hits: make([]int, n), spawned: map[uint32][]uint32{}}
	b.place(1)
	for _, a := range lastRoster(t, players[0]).GetSeats() {
		b.seats[a.UserId] = a.Seat
	}
	for i, p := range players {
		b.homes[i] = p.pos
	}

	// Mesure : 60 s au plus, sur la durée où des robots restent en vie (ADR 0010, point 10
	// et amendement). Le profil soutenu enchaîne les groupes, entractes exclus, jusqu'à
	// minDuration : un groupe de 12 robots ne tient que 12 à 17 s à ses 9 touches/s.
	type traffic struct{ in, out map[int64]int }
	totals := make([]traffic, n)
	for i := range totals {
		totals[i] = traffic{map[int64]int{}, map[int64]int{}}
	}
	var windows []window
	var elapsed time.Duration
	b.origin = time.Now()
	for number := uint32(1); ; number++ {
		if number > 1 {
			b.idle(number)
			b.place(number)
		}
		before := make([]traffic, n)
		for i, p := range players {
			before[i].in, before[i].out = p.rt.Traffic()
		}
		from := time.Now()
		b.play(from, from.Add(60*time.Second-elapsed))
		to := time.Now()
		time.Sleep(500 * time.Millisecond) // dernières trames, comptées
		for i, p := range players {
			in, out := p.rt.Traffic()
			for op, v := range diff(in, before[i].in) {
				totals[i].in[op] += v
			}
			for op, v := range diff(out, before[i].out) {
				totals[i].out[op] += v
			}
		}
		windows, elapsed = append(windows, window{from, to}), elapsed+to.Sub(from)
		t.Logf("profil %s, groupe %d : %v mesurées, %d robots détruits", profile.name, number, to.Sub(from).Round(10*time.Millisecond), len(b.killed))
		if elapsed >= profile.minDuration || len(b.killed) < len(b.robots) {
			break
		}
	}
	inWindow := func(at time.Time) int { // groupe mesuré à l'arrivée, -1 hors mesure
		for k, w := range windows {
			if !at.Before(w.from) && at.Before(w.to.Add(500*time.Millisecond)) {
				return k
			}
		}
		return -1
	}

	host, robots, seats, lastSent, hostSent, killed, start := players[0], b.robots, b.seats, b.lastSent, b.hostSent, b.killed, b.origin
	worst, hostID := 0.0, host.id()
	for i, p := range players {
		in, out := totals[i].in, totals[i].out
		received, sent := kbps(sum(in), elapsed), kbps(sum(out), elapsed)
		worst = max(worst, received, sent)
		v := &view{seats: map[uint32]*matchpb.PlayerState{}, robots: map[uint32]*matchpb.CompactRobotPose{}}
		type stream struct {
			window int
			seat   uint32 // 0 : robots
		}
		streams := map[stream][]sample{}
		frames, separate, damaged, kills, waveKills := 0, 0, 0, 0, 0
		intermissions := map[uint32]bool{}
		parts := map[string]int{} // octets de charge des trames, par partie
		data, arrivals := p.rt.ReceivedAt()
		for k, d := range data {
			switch op := matchpb.OpCode(d.GetOpCode()); op { //nolint:gosec // code de match
			case matchpb.OpCode_OP_CODE_SERVER_FRAME:
				f := &matchpb.ServerFrame{}
				if err := proto.Unmarshal(d.GetData(), f); err != nil {
					t.Fatal(err)
				}
				v.apply(t, f)
				waveKills += len(f.Kills)
				w := inWindow(arrivals[k])
				if w < 0 {
					continue
				}
				frames++
				damaged, kills = damaged+len(f.RobotsDamaged), kills+len(f.Kills)
				parts["trame"] += len(d.GetData())
				parts["poses"] += proto.Size(&matchpb.ServerFrame{Players: f.Players, PlayerDeltas: f.PlayerDeltas})
				parts["robots"] += proto.Size(&matchpb.ServerFrame{Robots: f.Robots})
				parts["événements"] += proto.Size(&matchpb.ServerFrame{FireIntents: f.FireIntents, RobotsDamaged: f.RobotsDamaged, Kills: f.Kills, Scores: f.Scores, Downed: f.Downed})
				arrived := arrivals[k].Sub(start).Seconds()
				for _, s := range f.Players {
					streams[stream{w, s.Seat}] = append(streams[stream{w, s.Seat}], sample{float64(s.Tick) / stepTicks, arrived})
				}
				for _, s := range f.PlayerDeltas {
					streams[stream{w, s.Seat}] = append(streams[stream{w, s.Seat}], sample{float64(v.seats[s.Seat].Tick) / stepTicks, arrived})
				}
				if f.Robots != nil {
					streams[stream{w, 0}] = append(streams[stream{w, 0}], sample{float64(f.Robots.Tick) / stepTicks, arrived})
				}
			case matchpb.OpCode_OP_CODE_WAVE_STATE:
				w := &matchpb.WaveState{}
				if err := proto.Unmarshal(d.GetData(), w); err != nil {
					t.Fatal(err)
				}
				if w.Phase != matchpb.MatchPhase_INTERMISSION || intermissions[w.Wave] {
					continue
				}
				// Issue #20 : avant chaque entracte, le dernier kill et l'état final de chaque
				// robot du groupe.
				intermissions[w.Wave] = true
				for _, id := range b.spawned[w.Wave] {
					if got := v.robots[id]; p.id() != hostID && got.GetState() != matchpb.RobotState_DESTROYED {
						t.Errorf("joueur %d : robot %d %v à l'entracte du groupe %d", i, id, got, w.Wave)
					}
				}
				if waveKills != len(b.spawned[w.Wave]) {
					t.Errorf("joueur %d : %d KillConfirmed avant l'entracte du groupe %d, %d robots", i, waveKills, w.Wave, len(b.spawned[w.Wave]))
				}
				waveKills = 0
			case 1, 2, 3, 6, 7, 8, 13, 18:
				separate++
			}
		}
		cleared := len(windows) - 1 // groupes entièrement détruits
		if len(killed) == len(robots) {
			cleared++
		}
		if len(intermissions) != cleared {
			t.Errorf("joueur %d : %d entractes annoncés, %d groupes détruits selon l'hôte", i, len(intermissions), cleared)
		}
		late := make([]float64, len(windows)) // au pire des flux, par groupe, en %
		for s, samples := range streams {
			late[s.window] = max(late[s.window], math.Round(1000*extrapolated(samples, 0.150))/10)
		}
		t.Logf("profil %s, joueur %d : reçu %.1f kbit/s %v, envoyé %.1f kbit/s %v (octets par code) ; %d ServerFrame (%.1f/s), charge des trames %v ; %.1f RobotDamaged/s, %d kills ; images extrapolées à 150 ms, au pire des flux de chaque groupe : %v %%",
			profile.name, i, received, in, sent, out, frames, float64(frames)/elapsed.Seconds(), parts, float64(damaged)/elapsed.Seconds(), kills, late)
		if separate > 0 || frames > int(elapsed.Seconds()*15)+15*len(windows) {
			t.Errorf("joueur %d : %d messages d'état ou d'événement envoyés seuls, %d ServerFrame en %v", i, separate, frames, elapsed)
		}
		// Reconstruction à l'identique : coéquipiers (pose envoyée) et robots du dernier
		// groupe (pose de l'hôte).
		for j, other := range players {
			got, want := v.seats[seats[other.id()]], lastSent[j]
			if j != i && (got == nil || got.Tick != want.Tick || !proto.Equal(got.PositionCm, want.PositionCm) || got.YawCdeg != want.YawCdeg ||
				got.PitchCdeg != want.PitchCdeg || got.InCover != want.InCover) {
				t.Errorf("joueur %d : siège de %d reconstruit %v, envoyé %v", i, j, got, want)
			}
		}
		for _, r := range robots {
			want := proto.CloneOf(hostSent[r.spawn.RobotId])
			if killed[r.spawn.RobotId] { // l'état « détruit » est celui du serveur
				want.State = matchpb.RobotState_DESTROYED
			}
			if id := r.spawn.RobotId; p.id() != hostID && !proto.Equal(v.robots[id], want) {
				t.Errorf("joueur %d : robot %d reconstruit %v, envoyé %v", i, id, v.robots[id], want)
			}
		}
		if codes := errorCodes(t, p); len(codes) > 0 {
			t.Errorf("joueur %d : %d MatchError, dont %s", i, len(codes), codes[0])
		}
	}
	t.Logf("profil %s : %v mesurées en %d groupes (au plus 60 s, robots en vie, entractes exclus ; au moins %v)", profile.name, elapsed.Round(10*time.Millisecond), len(windows), profile.minDuration)
	if profile.unblocked && len(killed) < len(robots) { // le profil soutenu va jusqu'au dernier robot
		t.Errorf("profil %s : %d robots détruits en %v, %d attendus", profile.name, len(killed), elapsed, len(robots))
	}
	if elapsed < profile.minDuration {
		t.Errorf("profil %s : %v de mesure, au moins %v demandées", profile.name, elapsed, profile.minDuration)
	}
	if worst >= budgetKbps {
		t.Errorf("profil %s : budget réseau dépassé : %.1f kbit/s au plus, budget %.0f kbit/s", profile.name, worst, budgetKbps)
	}
}

func kbps(bytes int, d time.Duration) float64 { return float64(bytes) * 8 / d.Seconds() / 1000 }

func sum(m map[int64]int) int {
	total := 0
	for _, v := range m {
		total += v
	}
	return total
}

func diff(after, before map[int64]int) map[int64]int {
	out := map[int64]int{}
	for op, v := range after {
		if d := v - before[op]; d > 0 {
			out[op] = d
		}
	}
	return out
}
