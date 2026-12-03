package squad

import (
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// migrationsTo rend les nouveaux hôtes annoncés par HostMigration depuis le dernier drain, et
// vérifie que chaque annonce est suivie d'un SquadRoster qui porte le même hôte.
func migrationsTo(h *harness) []string {
	h.t.Helper()
	out := h.drain()
	var to []string
	for _, m := range find(h, matchpb.OpCode_OP_CODE_HOST_MIGRATION, "", out, func() *matchpb.HostMigration { return &matchpb.HostMigration{} }) {
		to = append(to, h.s.userAt(m.NewHostSeat))
	}
	rosters := find(h, matchpb.OpCode_OP_CODE_SQUAD_ROSTER, "", out, func() *matchpb.SquadRoster { return &matchpb.SquadRoster{} })
	if len(to) > 0 && (len(rosters) == 0 || h.s.userAt(rosters[len(rosters)-1].HostSeat) != to[len(to)-1]) {
		h.t.Fatalf("migration vers %v sans SquadRoster qui l'annonce : %v", to, rosters)
	}
	return to
}

func (h *harness) pause(userID string, paused bool) {
	status := matchpb.PlayerStatus_ALIVE
	if paused {
		status = matchpb.PlayerStatus_PAUSED
	}
	h.send(userID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Position: vec(0, 1.5, 0), Status: status})
}

// Amendement de l'ADR 0008, point 4 (issue #20) : à une migration, le membre connecté le plus
// ancien dont le dernier PlayerState n'est pas PAUSED ; aucun : le plus ancien connecté.
func TestMigrationSkipsPausedMembers(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.join("p2", "p3", "p4")
	h.advance(time.Second)
	h.startWave()
	h.pause("p2", true)
	h.pause("p3", true)
	h.pause("p3", false) // seul le dernier PlayerState compte
	h.send("p4", matchpb.OpCode_OP_CODE_CLIENT_FRAME, &matchpb.ClientFrame{State: &matchpb.PlayerState{Status: matchpb.PlayerStatus_PAUSED}})
	h.drain()
	h.s.Disconnect("host", h.now)
	if got := migrationsTo(h); len(got) != 1 || got[0] != "p3" || h.s.Host() != "p3" {
		t.Fatalf("hôte perdu, p2 en pause : %v", got)
	}
	h.pause("p3", true)
	h.s.Disconnect("p3", h.now) // p2 et p4 en pause : le plus ancien connecté
	if got := migrationsTo(h); len(got) != 1 || got[0] != "p2" {
		t.Fatalf("aucun candidat hors pause : %v", got)
	}
	h.s.Connect("host", h.now) // l'ancien hôte revient sans PlayerState : l'hôte reste
	h.s.Disconnect("p2", h.now)
	if got := migrationsTo(h); len(got) != 1 || got[0] != "host" {
		t.Fatalf("p4 en pause, l'ancien hôte revenu : %v", got)
	}
}

// Amendement de l'ADR 0008, point 4 (issue #20) : en ENCOUNTER, un hôte qui n'envoie aucun
// robot (RobotSnapshot, CompactRobotSnapshot, ClientFrame) pendant 20 s passe la main au
// membre suivant, en sautant les membres en pause.
func TestSilentHostInEncounterIsPassed(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.join("p2", "p3", "p4")
	h.advance(time.Second)
	h.send("host", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 30})
	placed := &matchpb.PlacementReport{} // un PlacementReport ne compte pas comme un envoi de robots
	for _, id := range sortedKeys(h.s.robots) {
		placed.Robots = append(placed.Robots, &matchpb.RobotPlacement{RobotId: id, Position: vec(0, 0, 5)})
	}
	h.send("host", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, placed)
	robot := sortedKeys(h.s.robots)[0]
	pose := &matchpb.CompactRobotPose{RobotId: robot, Position: &matchpb.CompactVec3{ZCm: 500}}
	h.advance(19900 * time.Millisecond) // le délai part de l'entrée en ENCOUNTER
	if got := migrationsTo(h); len(got) != 0 {
		t.Fatalf("avant 20 s de combat : %v", got)
	}
	h.send("host", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{Robots: []*matchpb.CompactRobotPose{pose}})
	h.advance(10 * time.Second)
	h.send("host", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{Deltas: []*matchpb.RobotDelta{{RobotId: robot, DxCm: 1}}})
	h.advance(10 * time.Second)
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, &matchpb.RobotSnapshot{Robots: []*matchpb.RobotPose{{RobotId: robot, Position: vec(0, 0, 5)}}})
	h.advance(10 * time.Second)
	h.send("host", matchpb.OpCode_OP_CODE_CLIENT_FRAME, &matchpb.ClientFrame{Robots: &matchpb.CompactRobotSnapshot{Robots: []*matchpb.CompactRobotPose{pose}}})
	h.advance(10 * time.Second)
	// Sans robot, ces messages ne comptent pas.
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, &matchpb.RobotSnapshot{Tick: 3})
	h.send("host", matchpb.OpCode_OP_CODE_CLIENT_FRAME, &matchpb.ClientFrame{Robots: &matchpb.CompactRobotSnapshot{Tick: 4}})
	h.pause("p2", true)
	h.advance(9900 * time.Millisecond)
	if got := migrationsTo(h); len(got) != 0 || h.s.Host() != "host" {
		t.Fatalf("hôte qui envoie ses robots : %v", got)
	}
	h.advance(200 * time.Millisecond)
	if got := migrationsTo(h); len(got) != 1 || got[0] != "p3" {
		t.Fatalf("hôte muet 20 s, p2 en pause : %v", got)
	}
	// Le nouvel hôte a 20 s pleines, même si l'ancien s'est tu avant la migration.
	h.advance(19 * time.Second)
	h.s.Disconnect("p3", h.now)
	if got := migrationsTo(h); len(got) != 1 || got[0] != "host" {
		t.Fatalf("perte de p3 : %v", got)
	}
	h.advance(19900 * time.Millisecond)
	if got := migrationsTo(h); len(got) != 0 {
		t.Fatalf("hôte désigné depuis moins de 20 s : %v", got)
	}
	h.advance(200 * time.Millisecond)
	if got := migrationsTo(h); len(got) != 1 || got[0] != "p4" {
		t.Fatalf("p2 en pause, p3 parti : %v", got)
	}
	// Seul connecté : il reste hôte et le délai repart, il ne passe pas la main dès qu'un
	// membre revient.
	h.s.Disconnect("host", h.now)
	h.s.Disconnect("p2", h.now)
	h.advance(20 * time.Second)
	h.s.Connect("host", h.now)
	h.advance(15 * time.Second)
	if got := migrationsTo(h); len(got) != 0 || h.s.Host() != "p4" {
		t.Fatalf("seul connecté puis retour de l'hôte d'origine : %v", got)
	}
	h.advance(6 * time.Second)
	if got := migrationsTo(h); len(got) != 1 || got[0] != "host" {
		t.Fatalf("p4 muet 20 s depuis le dernier passage : %v", got)
	}
}

// En SCANNING, la règle de l'amendement s'applique aussi au passage de l'hôte muet.
func TestSilentScanningHostSkipsPausedMember(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.join("p2", "p3")
	h.pause("p2", true)
	h.advance(20100 * time.Millisecond)
	if got := migrationsTo(h); h.s.Phase() != matchpb.MatchPhase_SCANNING || len(got) != 1 || got[0] != "p3" {
		t.Fatalf("hôte muet en SCANNING, p2 en pause : %v, %v", h, got)
	}
}

// Le passage de l'hôte muet suit l'ordre des places à partir de l'hôte, en boucle.
func TestSilentHostIsPassedInSeatOrder(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.join("p2", "p3")
	var got []string
	for range 3 {
		h.advance(20100 * time.Millisecond)
		got = append(got, migrationsTo(h)...)
	}
	if h.s.Phase() != matchpb.MatchPhase_SCANNING || len(got) != 3 || got[0] != "p2" || got[1] != "p3" || got[2] != "host" {
		t.Fatalf("passages en SCANNING : %v, %v", h, got)
	}
}
