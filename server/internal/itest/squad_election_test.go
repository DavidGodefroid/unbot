//go:build integration

package itest

import (
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// pause envoie un PlayerState PAUSED de p et attend que q le voie dans un ServerFrame : le
// serveur l'a appliqué avant la suite du scénario.
func pause(t *testing.T, matchID string, p, q *squadPlayer) {
	t.Helper()
	p.send(t, matchID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Tick: 2, Position: p.pos, Status: matchpb.PlayerStatus_PAUSED})
	seat := seatOf(p.session.UserID)
	await(t, "pause publiée", func() bool {
		for _, f := range received(t, q, matchpb.OpCode_OP_CODE_SERVER_FRAME, func() *matchpb.ServerFrame { return &matchpb.ServerFrame{} }) {
			for _, s := range f.GetPlayers() {
				if s.GetSeat() == seat && s.GetStatus() == matchpb.PlayerStatus_PAUSED {
					return true
				}
			}
			for _, d := range f.GetPlayerDeltas() {
				if d.GetSeat() == seat && d.GetStatus() == matchpb.PlayerStatus_PAUSED {
					return true
				}
			}
		}
		return false
	})
}

// migrations rend les sièges des nouveaux hôtes reçus par p.
func migrations(t *testing.T, p *squadPlayer) []uint32 {
	var seats []uint32
	for _, m := range received(t, p, matchpb.OpCode_OP_CODE_HOST_MIGRATION, func() *matchpb.HostMigration { return &matchpb.HostMigration{} }) {
		seats = append(seats, m.GetNewHostSeat())
	}
	return seats
}

// awaitHost attend la n-ième migration vers seat, annoncée aussi par SquadRoster.
func awaitHost(t *testing.T, p *squadPlayer, n int, seat uint32) {
	t.Helper()
	await(t, "migration d'hôte", func() bool {
		got := migrations(t, p)
		return len(got) >= n && got[n-1] == seat && lastRoster(t, p).GetHostSeat() == seat
	})
	if got := migrations(t, p); len(got) != n {
		t.Fatalf("migrations : %v", got)
	}
}

// Amendement de l'ADR 0008 (issue #20) : à la perte de l'hôte, le membre connecté le plus
// ancien hors pause reprend ; sans candidat hors pause, le plus ancien connecté.
func TestSquadElectionSkipsPausedEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "election-pause")
	startEncounter(t, matchID, players[0])
	pause(t, matchID, players[1], players[3])
	players[0].rt.Close()
	awaitHost(t, players[3], 1, 3)
	pause(t, matchID, players[3], players[1])
	players[2].rt.Close() // sièges 2 et 4 en pause : le siège 2
	awaitHost(t, players[3], 2, 2)
}

// Amendement de l'ADR 0008 (issue #20) : en ENCOUNTER, l'hôte qui n'envoie aucun robot
// pendant 20 s passe la main au suivant hors pause, annoncé par HostMigration et
// SquadRoster.
func TestSquadSilentHostEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "election-silent")
	startEncounter(t, matchID, players[0]) // dernier RobotSnapshot de l'hôte il y a 1 s
	pause(t, matchID, players[1], players[3])
	time.Sleep(16 * time.Second)
	if got := migrations(t, players[3]); len(got) != 0 {
		t.Fatalf("migration avant 20 s de silence : %v", got)
	}
	awaitHost(t, players[3], 1, 3)
	if lastWave(t, players[3], matchpb.MatchPhase_ENCOUNTER) == nil || lastWave(t, players[3], matchpb.MatchPhase_INTERMISSION) != nil {
		t.Fatal("migration hors combat")
	}
}
