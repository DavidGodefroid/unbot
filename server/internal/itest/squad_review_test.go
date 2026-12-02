//go:build integration

package itest

import (
	"math"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// Scénarios de la relecture du match d'escouade (issue #20), joués contre Nakama et
// corrigés selon l'ADR 0008.

func (p *squadPlayer) id() string { return p.session.UserID }

func length(v *matchpb.Vec3) float64 {
	return math.Sqrt(float64(v.X)*float64(v.X) + float64(v.Y)*float64(v.Y) + float64(v.Z)*float64(v.Z))
}

func sub(a, b *matchpb.Vec3) *matchpb.Vec3 {
	return &matchpb.Vec3{X: a.X - b.X, Y: a.Y - b.Y, Z: a.Z - b.Z}
}

// toward rend la direction unitaire de from vers to.
func toward(from, to *matchpb.Vec3) *matchpb.Vec3 {
	d := sub(to, from)
	n := float32(length(d))
	return &matchpb.Vec3{X: d.X / n, Y: d.Y / n, Z: d.Z / n}
}

// healthOf rend la dernière vie de userID annoncée à p, -1 sans annonce.
func healthOf(t *testing.T, p *squadPlayer, userID string) int32 {
	health := int32(-1)
	for _, u := range received(t, p, matchpb.OpCode_OP_CODE_SCORE_UPDATE, func() *matchpb.ScoreUpdate { return &matchpb.ScoreUpdate{} }) {
		if u.UserId == userID {
			health = u.Health
		}
	}
	return health
}

// robotShot fait tirer le robot sur target ; target déclare le tir touché ou bloqué.
func robotShot(t *testing.T, matchID string, host, target *squadPlayer, robotID, seq uint32, blocked bool) {
	t.Helper()
	host.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: robotID, TargetUserId: target.id(), Muzzle: robotTarget, ShotSeq: seq})
	time.Sleep(300 * time.Millisecond)
	target.send(t, matchID, matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: robotID, ShotSeq: seq, Blocked: blocked})
	time.Sleep(300 * time.Millisecond)
}

// hurt fait tirer les robots un à un sur target jusqu'à ce que sa vie passe sous below.
func hurt(t *testing.T, matchID string, host, target *squadPlayer, spawns []*matchpb.RobotSpawn, below int32) {
	t.Helper()
	for round := uint32(1); round <= 5; round++ {
		for _, spawn := range spawns {
			if health := healthOf(t, target, target.id()); health >= 0 && health < below {
				return
			}
			robotShot(t, matchID, host, target, spawn.RobotId, round, false)
		}
		time.Sleep(4 * time.Second) // pause entre deux tirs et nouvelle visée
	}
	t.Fatalf("vie de %s toujours à %d", target.id(), healthOf(t, target, target.id()))
}

// PlayerState.in_cover : la vie ne remonte qu'à couvert (ADR 0008, point 2).
func TestSquadRegenerationNeedsCoverEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "cover")
	spawns := startEncounter(t, matchID, players[0])
	time.Sleep(1500 * time.Millisecond)
	target := players[1]
	hurt(t, matchID, players[0], target, spawns, 50)
	hurtAt := healthOf(t, target, target.id())
	stream := func(cover bool, d time.Duration) {
		for end := time.Now().Add(d); time.Now().Before(end); time.Sleep(100 * time.Millisecond) {
			target.send(t, matchID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Position: target.pos, InCover: cover})
		}
	}
	stream(false, 6*time.Second) // régénération après 4 s sans dégât
	if health := healthOf(t, target, target.id()); health != hurtAt {
		t.Fatalf("vie %d → %d à découvert", hurtAt, health)
	}
	stream(true, 3*time.Second)
	if health := healthOf(t, target, target.id()); health <= hurtAt {
		t.Fatalf("vie %d → %d à couvert", hurtAt, health)
	}
}
