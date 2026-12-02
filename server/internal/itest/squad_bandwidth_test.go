//go:build integration

package itest

import (
	"math"
	"slices"
	"testing"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// budgetKbps est le budget réseau d'un client (docs/spec.md, section 5 ; ADR 0008, point 9).
const budgetKbps = 20.0

// robotAt rend la position du robot i de 12, à 30 m du centre : les pairs sont immobiles,
// les impairs tournent à 1 m/s.
func robotAt(i int, at float64) *matchpb.Vec3 {
	angle := float64(i) * 2 * math.Pi / 12
	if i%2 == 1 {
		angle += at / 30
	}
	return &matchpb.Vec3{X: float32(30 * math.Cos(angle)), Z: float32(30 * math.Sin(angle))}
}

// orientation rend un quaternion de lacet et de tangage, comme un téléphone tenu à la main.
func orientation(yaw, pitch float64) *matchpb.Quat {
	cy, sy, cp, sp := math.Cos(yaw/2), math.Sin(yaw/2), math.Cos(pitch/2), math.Sin(pitch/2)
	return &matchpb.Quat{X: float32(cy * sp), Y: float32(sy * cp), Z: float32(-sy * sp), W: float32(cy * cp)}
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

// Critère de l'ADR 0008, point 9 : 60 s de combat à 4 joueurs et 12 robots dont la moitié
// se déplacent. Chaque client envoie son PlayerState à 10 Hz en marchant, l'hôte ses robots
// compacts à 10 Hz ; un robot tire chaque seconde (tir déclaré bloqué), un joueur tire
// chaque seconde. Octets de charge utile WebSocket, reçus et envoyés, par client.
func TestSquadBandwidthEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "bandwidth")
	host := players[0]
	host.send(t, matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 200})
	var wave *matchpb.WaveState
	await(t, "composition du groupe", func() bool { wave = lastWave(t, host, matchpb.MatchPhase_ENCOUNTER); return wave != nil })
	spawns := wave.Spawns
	if len(spawns) != 12 {
		t.Fatalf("%d robots, 12 attendus (plus de 100 m², quatre joueurs)", len(spawns))
	}
	report := &matchpb.PlacementReport{}
	health := map[uint32]int{}
	for i, s := range spawns {
		report.Robots = append(report.Robots, &matchpb.RobotPlacement{RobotId: s.RobotId, Position: robotAt(i, 0)})
		health[s.RobotId] = map[matchpb.RobotType]int{matchpb.RobotType_SCOUT: 40, matchpb.RobotType_SOLDIER: 100}[s.Type]
	}
	host.send(t, matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, report)
	time.Sleep(2 * time.Second)

	homes := make([]*matchpb.Vec3, len(players))
	for i, p := range players {
		homes[i] = p.pos
	}
	type traffic struct{ in, out map[int64]int }
	before := make([]traffic, len(players))
	marks := make([]int, len(players))
	for i, p := range players {
		before[i].in, before[i].out = p.rt.Traffic()
		marks[i] = len(p.rt.Received())
	}
	start := time.Now()
	shooter, target := 0, 0
	for tick := 0; tick < 600; tick++ {
		at := time.Since(start).Seconds()
		for i, p := range players {
			phase := at*0.5 + float64(i)
			p.pos = &matchpb.Vec3{X: homes[i].X + float32(math.Cos(phase)), Y: 1.5 + float32(0.05*math.Sin(3*phase)), Z: homes[i].Z + float32(math.Sin(phase))}
			p.send(t, matchID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{
				Tick: uint32(tick), Position: p.pos, Rotation: orientation(phase, 0.2+0.1*math.Sin(phase)), InCover: tick%50 < 25,
			})
		}
		full := tick%10 == 0
		snapshot := &matchpb.CompactRobotSnapshot{Tick: uint32(tick), Full: full}
		for i, s := range spawns {
			if full || i%2 == 1 {
				pos := robotAt(i, at)
				snapshot.Robots = append(snapshot.Robots, &matchpb.CompactRobotPose{
					RobotId: s.RobotId, Position: &matchpb.CompactVec3{XCm: int32(pos.X * 100), ZCm: int32(pos.Z * 100)},
					YawCdeg: int32(math.Mod(at*1000+float64(i)*3000, 36000)) - 18000, State: matchpb.RobotState_ADVANCING,
					TargetSeat: uint32(i%4 + 1), AimProgress: uint32(tick % 256),
				})
			}
		}
		host.send(t, matchID, matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, snapshot)
		switch tick % 10 {
		case 2: // un joueur tire sur un robot qui garde plus de 20 points de vie
			p := players[shooter%4]
			shooter++
			for i := range spawns {
				s := spawns[(shooter+i)%len(spawns)]
				if health[s.RobotId] > 20 {
					pos := robotAt(slices.Index(spawns, s), at)
					p.shootAt(t, matchID, s.RobotId, matchpb.WeaponId_PISTOL, pos, toward(p.pos, pos))
					health[s.RobotId] -= 11
					break
				}
			}
		case 5: // un robot immobile tire sur un joueur
			robot := spawns[2*((tick/10)%6)]
			host.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{
				RobotId: robot.RobotId, TargetUserId: players[target%4].id(), Muzzle: robotAt(2*((tick/10)%6), 0), ShotSeq: uint32(tick),
			})
		case 8:
			players[target%4].send(t, matchID, matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{
				RobotId: spawns[2*((tick/10)%6)].RobotId, ShotSeq: uint32(tick - 3), Blocked: true,
			})
			target++
		}
		time.Sleep(time.Until(start.Add(time.Duration(tick+1) * 100 * time.Millisecond)))
	}
	elapsed := time.Since(start)
	worst := 0.0
	for i, p := range players {
		in, out := p.rt.Traffic()
		in, out = diff(in, before[i].in), diff(out, before[i].out)
		frames, relays, updates := 0, 0, 0
		for _, data := range p.rt.Received()[marks[i]:] {
			switch data.GetOpCode() {
			case int64(matchpb.OpCode_OP_CODE_SERVER_FRAME):
				frames++
				frame := &matchpb.ServerFrame{}
				if err := proto.Unmarshal(data.GetData(), frame); err != nil {
					t.Fatal(err)
				}
				updates += len(frame.Players)
			case int64(matchpb.OpCode_OP_CODE_PLAYER_STATE), int64(matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT):
				relays++
			}
		}
		received, sent := kbps(sum(in), elapsed), kbps(sum(out), elapsed)
		worst = max(worst, received, sent)
		t.Logf("joueur %d : reçu %.1f kbit/s %v, envoyé %.1f kbit/s %v (octets par code d'opération), %d ServerFrame, %.1f PlayerState par seconde et par coéquipier",
			i, received, in, sent, out, frames, float64(updates)/3/elapsed.Seconds())
		// Au plus un ServerFrame par pas de 10 Hz ; une trame sans changement n'est pas envoyée.
		if relays > 0 || frames == 0 || frames > 660 {
			t.Errorf("joueur %d : %d relais un par un de 1 et 2, %d ServerFrame en %v (10 Hz au plus)", i, relays, frames, elapsed)
		}
	}
	if errs := errorCodes(t, players[0]); len(errs) > 0 {
		t.Errorf("%d erreurs de l'hôte, dont %s", len(errs), errs[0])
	}
	if worst >= budgetKbps {
		t.Errorf("budget réseau dépassé : %.1f kbit/s au plus, budget %.0f kbit/s", worst, budgetKbps)
	}
}
