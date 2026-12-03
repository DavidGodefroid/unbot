//go:build integration

package itest

import (
	"slices"
	"testing"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// fireIntentsOf rend les tirs du robot robotID relayés à p.
func fireIntentsOf(t *testing.T, p *squadPlayer, robotID uint32) []*matchpb.RobotFireIntent {
	var out []*matchpb.RobotFireIntent
	for _, intent := range received(t, p, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, func() *matchpb.RobotFireIntent { return &matchpb.RobotFireIntent{} }) {
		if intent.RobotId == robotID {
			out = append(out, intent)
		}
	}
	return out
}

// framedFireIntentsOf rend les tirs du robot robotID reçus par p dans ses ServerFrame
// seulement : le client ne les lit que là (ADR 0010, point 5).
func framedFireIntentsOf(t *testing.T, p *squadPlayer, robotID uint32) []*matchpb.RobotFireIntent {
	var out []*matchpb.RobotFireIntent
	for _, data := range p.rt.Received() {
		if data.GetOpCode() != int64(matchpb.OpCode_OP_CODE_SERVER_FRAME) {
			continue
		}
		frame := &matchpb.ServerFrame{}
		if err := proto.Unmarshal(data.GetData(), frame); err != nil {
			t.Fatal(err)
		}
		for _, intent := range frame.FireIntents {
			if intent.RobotId == robotID {
				out = append(out, intent)
			}
		}
	}
	return out
}

// Issue #23, amendement de l'ADR 0008 : l'hôte reçoit le tir accepté d'un de ses robots
// quand il en est la cible, et y répond comme un coéquipier ; il ne reçoit pas les tirs sur
// les autres ; un tir refusé n'est relayé à personne et le MatchError ne va qu'à l'hôte.
func TestSquadHostTargetedByItsRobotsEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "host-target")
	spawns := startEncounter(t, matchID, players[0])
	if len(spawns) < 2 {
		t.Fatalf("%d robots dans le groupe, deux attendus au moins", len(spawns))
	}
	host, mate := players[0], players[1]
	time.Sleep(1500 * time.Millisecond) // temps de visée (2 s au plus) écoulé depuis le placement
	self, other := spawns[0].RobotId, spawns[1].RobotId

	host.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: self, TargetSeat: 1, Muzzle: robotTarget, ShotSeq: 1})
	await(t, "relais à l'hôte, dans un ServerFrame, du tir qui le vise", func() bool { return len(framedFireIntentsOf(t, host, self)) == 1 })
	if got := fireIntentsOf(t, host, self); len(got) != 1 {
		t.Errorf("relais à l'hôte hors ServerFrame : %v", got)
	}
	if got := framedFireIntentsOf(t, host, self)[0]; got.TargetSeat != 1 || got.TargetUserId != "" || got.ShotSeq != 1 {
		t.Errorf("relais à l'hôte : %v", got)
	}
	host.send(t, matchID, matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: self, ShotSeq: 1})
	await(t, "vie de l'hôte en baisse", func() bool { health := healthOf(t, mate, host.id()); return health >= 0 && health < 100 })

	// Rafale entière d'un robot sur un coéquipier, puis un tir de plus sur l'hôte : refusé
	// pour la cadence (rafale finie, pause pas écoulée).
	burst := map[matchpb.RobotType]uint32{matchpb.RobotType_SCOUT: 1, matchpb.RobotType_SOLDIER: 3, matchpb.RobotType_BRUTE: 1, matchpb.RobotType_MARKSMAN: 1}[spawns[1].Type]
	for seq := uint32(1); seq <= burst; seq++ {
		host.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: other, TargetSeat: 2, Muzzle: robotTarget, ShotSeq: seq})
	}
	host.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: other, TargetSeat: 1, Muzzle: robotTarget, ShotSeq: burst + 1})
	await(t, "rafale relayée au coéquipier", func() bool { return len(fireIntentsOf(t, mate, other)) == int(burst) })
	await(t, "refus du tir de trop", func() bool { return len(errorCodes(t, host)) > 0 })
	time.Sleep(500 * time.Millisecond) // un relais en trop aurait le temps d'arriver
	if got := fireIntentsOf(t, host, other); len(got) != 0 {
		t.Errorf("l'hôte reçoit des tirs qui ne le visent pas ou refusés : %v", got)
	}
	for i, p := range players[1:] {
		for _, intent := range fireIntentsOf(t, p, other) {
			if intent.ShotSeq > burst || intent.TargetSeat != 2 {
				t.Errorf("joueur %d : relais inattendu %v", i+2, intent)
			}
		}
		if codes := errorCodes(t, p); len(codes) != 0 {
			t.Errorf("joueur %d : erreurs %v", i+2, codes)
		}
	}
	if codes := errorCodes(t, host); !slices.Equal(codes, []string{"FIRE_RATE"}) {
		t.Errorf("erreurs de l'hôte : %v", codes)
	}
}
