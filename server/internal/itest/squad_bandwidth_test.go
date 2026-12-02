//go:build integration

package itest

import (
	"math"
	"sort"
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
	// minDuration : durée minimale de la mesure. Le profil s'arrête au plus tard à 60 s, ou
	// plus tôt quand tous les robots sont détruits (ADR 0010, amendement : le profil soutenu
	// se mesure sur la durée où des robots restent en vie, au moins 15 s ; avec les points de
	// vie de robots.json, l'escouade les détruit en 16 à 27 s).
	minDuration time.Duration
}

var (
	lightProfile     = eventProfile{name: "léger", hitsPerPlayer: 0.25, robotShots: 1, minDuration: 59 * time.Second}
	sustainedProfile = eventProfile{name: "soutenu", hitsPerPlayer: 2.25, robotShots: 4, unblocked: true, minDuration: 15 * time.Second}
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
		t.Run(profile.name, func(t *testing.T) { measureBandwidth(t, profile) })
	}
}

func measureBandwidth(t *testing.T, profile eventProfile) {
	// Niveau 10 : la composition la plus résistante (1 120 points de vie), pour que le
	// profil soutenu dure le plus longtemps possible.
	matchID, players := openSquadWith(t, "bandwidth-"+profile.name, func(i int, s *Session) {
		if i == 0 {
			seedState(t, s.UserID, 13500, 0, 0, 0)
		}
	})
	host := players[0]
	host.send(t, matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 200})
	var wave *matchpb.WaveState
	await(t, "composition du groupe", func() bool { wave = lastWave(t, host, matchpb.MatchPhase_ENCOUNTER); return wave != nil })
	if len(wave.Spawns) != 12 {
		t.Fatalf("%d robots, 12 attendus", len(wave.Spawns))
	}
	health := map[matchpb.RobotType]int{matchpb.RobotType_SCOUT: 40, matchpb.RobotType_SOLDIER: 100, matchpb.RobotType_BRUTE: 250, matchpb.RobotType_MARKSMAN: 80}
	robots, report := make([]*hostRobot, 12), &matchpb.PlacementReport{}
	placed := time.Now()
	for i, s := range wave.Spawns {
		robots[i] = &hostRobot{spawn: s, i: i, health: health[s.Type], placed: placed}
		report.Robots = append(report.Robots, &matchpb.RobotPlacement{RobotId: s.RobotId, Position: meters(robots[i].pose(0).Position)})
	}
	host.send(t, matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, report)
	seats := map[string]uint32{}
	for _, a := range lastRoster(t, host).GetSeats() {
		seats[a.UserId] = a.Seat
	}
	homes := make([]*matchpb.Vec3, len(players))
	for i, p := range players {
		homes[i] = p.pos
	}

	type traffic struct{ in, out map[int64]int }
	before := make([]traffic, len(players))
	for i, p := range players {
		before[i].in, before[i].out = p.rt.Traffic()
	}
	start := time.Now()
	clock := func() float64 { return time.Since(start).Seconds() + 10 } // ticks après ceux de openSquad
	lastSent := make([]*matchpb.PlayerState, len(players))
	hostSent := map[uint32]*matchpb.CompactRobotPose{}
	nextFrame := make([]time.Time, len(players))
	nextShot := make([]time.Time, len(players))
	shots := make([]int, len(players))
	for i := range players {
		nextFrame[i] = start.Add(time.Duration(i) * phaseOffset)
		// Après l'arrivée des robots (invulnérables 0,5 s), en phase décalée d'un joueur à l'autre.
		nextShot[i] = start.Add(time.Second + time.Duration(float64(i)/profile.hitsPerPlayer/4*float64(time.Second)))
	}
	nextFull, nextRobotShot, robotSeq, target := start, start.Add(500*time.Millisecond), uint32(0), 0
	type pendingReport struct {
		at  time.Time
		to  *squadPlayer
		msg *matchpb.DamageReport
	}
	var pending []pendingReport
	// Fin du profil : le dernier KillConfirmed reçu par l'hôte, et non la vie que les
	// clients décomptent : un tir refusé par le serveur la fausserait (issue #20).
	killed, read := map[uint32]bool{}, 0
	alive := func() bool {
		data := host.rt.Received()
		for _, d := range data[read:] {
			f := &matchpb.ServerFrame{}
			if d.GetOpCode() == int64(matchpb.OpCode_OP_CODE_SERVER_FRAME) && proto.Unmarshal(d.GetData(), f) == nil {
				for _, k := range f.Kills {
					killed[k.RobotId] = true
				}
			}
		}
		read = len(data)
		return len(killed) < len(robots)
	}
	hits := make([]int, len(players)) // tirs de robots visant chaque joueur
	end := start.Add(60 * time.Second)
	for now := time.Now(); now.Before(end) && alive(); now = time.Now() {
		at := clock()
		for i, p := range players { // ClientFrame à 10 Hz, en phase décalée
			if now.Before(nextFrame[i]) {
				continue
			}
			nextFrame[i] = nextFrame[i].Add(sendEvery)
			state := playerPose(i, homes[i], at)
			p.pos, lastSent[i] = meters(state.PositionCm), state
			frame := &matchpb.ClientFrame{State: state}
			if i == 0 {
				snapshot := &matchpb.CompactRobotSnapshot{Tick: state.Tick}
				full := !now.Before(nextFull)
				if full {
					nextFull, snapshot.Full = nextFull.Add(fullEvery), true
				}
				for _, r := range robots {
					pose := r.pose(at)
					switch base := hostSent[pose.RobotId]; {
					case full:
						snapshot.Robots = append(snapshot.Robots, pose)
					case !proto.Equal(base, pose):
						snapshot.Deltas = append(snapshot.Deltas, robotDeltaOf(base, pose))
					}
					hostSent[pose.RobotId] = proto.CloneOf(pose)
				}
				frame.Robots = snapshot
			}
			if err := p.rt.SendMode(matchID, int64(matchpb.OpCode_OP_CODE_CLIENT_FRAME), frame, false); err != nil {
				t.Fatal(err)
			}
		}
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
	elapsed := time.Since(start)
	time.Sleep(500 * time.Millisecond) // dernières trames

	worst, hostID := 0.0, host.id()
	for i, p := range players {
		in, out := p.rt.Traffic()
		in, out = diff(in, before[i].in), diff(out, before[i].out)
		received, sent := kbps(sum(in), elapsed), kbps(sum(out), elapsed)
		worst = max(worst, received, sent)
		v := &view{seats: map[uint32]*matchpb.PlayerState{}, robots: map[uint32]*matchpb.CompactRobotPose{}}
		streams := map[uint32][]sample{} // par siège ; 0 : robots
		frames, separate, damaged, kills, allKills, intermission := 0, 0, 0, 0, 0, false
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
				if !intermission {
					allKills += len(f.Kills)
				}
				if arrivals[k].Before(start) {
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
					streams[s.Seat] = append(streams[s.Seat], sample{float64(s.Tick) / stepTicks, arrived})
				}
				for _, s := range f.PlayerDeltas {
					streams[s.Seat] = append(streams[s.Seat], sample{float64(v.seats[s.Seat].Tick) / stepTicks, arrived})
				}
				if f.Robots != nil {
					streams[0] = append(streams[0], sample{float64(f.Robots.Tick) / stepTicks, arrived})
				}
			case matchpb.OpCode_OP_CODE_WAVE_STATE:
				w := &matchpb.WaveState{}
				if err := proto.Unmarshal(d.GetData(), w); err != nil {
					t.Fatal(err)
				}
				if w.Phase != matchpb.MatchPhase_INTERMISSION || intermission {
					continue
				}
				// Issue #20 : avant l'entracte, le dernier kill et l'état final de chaque robot.
				intermission = true
				for _, r := range robots {
					if got := v.robots[r.spawn.RobotId]; p.id() != hostID && got.GetState() != matchpb.RobotState_DESTROYED {
						t.Errorf("joueur %d : robot %d %v à l'entracte", i, r.spawn.RobotId, got)
					}
				}
				if allKills != len(robots) {
					t.Errorf("joueur %d : %d KillConfirmed avant l'entracte, %d robots", i, allKills, len(robots))
				}
			case 1, 2, 3, 6, 7, 8, 13, 18:
				separate++
			}
		}
		if intermission != (len(killed) == len(robots)) {
			t.Errorf("joueur %d : entracte annoncé %v, %d robots détruits selon l'hôte", i, intermission, len(killed))
		}
		worstLate := 0.0
		for _, s := range streams {
			worstLate = max(worstLate, extrapolated(s, 0.150))
		}
		t.Logf("profil %s, joueur %d : reçu %.1f kbit/s %v, envoyé %.1f kbit/s %v (octets par code) ; %d ServerFrame (%.1f/s), charge des trames %v ; %.1f RobotDamaged/s, %d kills ; images extrapolées à 150 ms : %.1f %% au pire des flux",
			profile.name, i, received, in, sent, out, frames, float64(frames)/elapsed.Seconds(), parts, float64(damaged)/elapsed.Seconds(), kills, 100*worstLate)
		if separate > 0 || frames > int(elapsed.Seconds()*15)+15 {
			t.Errorf("joueur %d : %d messages d'état ou d'événement envoyés seuls, %d ServerFrame en %v", i, separate, frames, elapsed)
		}
		// Reconstruction à l'identique : coéquipiers (pose envoyée) et robots (pose de l'hôte).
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
	t.Logf("profil %s : %v mesurées (au plus 60 s, jusqu'au dernier robot détruit ; au moins %v)", profile.name, elapsed.Round(time.Second), profile.minDuration)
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
