package squad

import (
	"slices"
	"testing"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// rosterOf résume un SquadRoster : « siège:joueur:connecté » par place, puis l'hôte.
func rosterOf(r *matchpb.SquadRoster) []string {
	var out []string
	for _, seat := range r.GetSeats() {
		connected := "non"
		if seat.GetConnected() {
			connected = "oui"
		}
		out = append(out, string(rune('0'+seat.GetSeat()))+":"+seat.GetUserId()+":"+connected)
	}
	return append(out, "hôte "+string(rune('0'+r.GetHostSeat())))
}

func rosters(h *harness, userID string, out []Outgoing) [][]string {
	var all [][]string
	for _, r := range find(h, matchpb.OpCode_OP_CODE_SQUAD_ROSTER, userID, out, func() *matchpb.SquadRoster { return &matchpb.SquadRoster{} }) {
		all = append(all, rosterOf(r))
	}
	return all
}

// ADR 0010, point 2 : SquadRoster à chaque entrée (d'abord à l'entrant), reprise comprise,
// à chaque départ et à chaque migration ; HostMigration porte le siège du nouvel hôte.
func TestSquadRoster(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.drain()
	h.join("p2")
	out := h.drain()
	if out[0].Op != matchpb.OpCode_OP_CODE_SQUAD_ROSTER || !slices.Equal(out[0].To, []string{"p2"}) {
		t.Fatalf("premier message de l'entrée : %v vers %v", out[0].Op, out[0].To)
	}
	want := []string{"1:host:oui", "2:p2:oui", "hôte 1"}
	if got := rosters(h, "host", out); len(got) != 1 || !slices.Equal(got[0], want) {
		t.Errorf("hôte : %v", got)
	}
	if got := rosters(h, "p2", out); len(got) != 1 || !slices.Equal(got[0], want) {
		t.Errorf("entrant : %v", got)
	}
	h.join("p3")
	h.drain()
	h.s.Disconnect("host", h.now) // départ et migration : une seule annonce, avec le nouvel hôte
	out = h.drain()
	migrations := find(h, matchpb.OpCode_OP_CODE_HOST_MIGRATION, "p3", out, func() *matchpb.HostMigration { return &matchpb.HostMigration{} })
	if len(migrations) != 1 || migrations[0].NewHostSeat != 2 || migrations[0].NewHostUserId != "" {
		t.Errorf("migration : %v", migrations)
	}
	if got := rosters(h, "p3", out); len(got) != 1 || !slices.Equal(got[0], []string{"1:host:non", "2:p2:oui", "3:p3:oui", "hôte 2"}) {
		t.Errorf("après le départ de l'hôte : %v", got)
	}
	h.s.Connect("host", h.now) // reprise : siège gardé, l'hôte reste p2
	if got := rosters(h, "p2", h.drain()); len(got) != 1 || !slices.Equal(got[0], []string{"1:host:oui", "2:p2:oui", "3:p3:oui", "hôte 2"}) {
		t.Errorf("après la reprise : %v", got)
	}
	h.s.Disconnect("p3", h.now)
	h.drain()
	h.advance(31 * time.Second) // place libérée ; l'hôte silencieux en SCANNING est passé à host
	if got := rosters(h, "p2", h.drain()); len(got) != 1 || !slices.Equal(got[0], []string{"1:host:oui", "2:p2:oui", "hôte 1"}) {
		t.Errorf("après la place libérée : %v", got)
	}
	if got := rosters(h, "", h.drain()); len(got) != 0 {
		t.Errorf("annonce sans changement : %v", got)
	}
}

// ADR 0010, point 3 et amendement : les événements ne portent que les sièges, identifiants
// vides ; l'hôte peut désigner la cible d'un tir de robot par son siège.
func TestEventsCarrySeats(t *testing.T) {
	h := combat(t)
	soldier := h.robotOf("SOLDIER")
	h.advance(3 * time.Second)
	h.drain()
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: soldier, TargetSeat: 3, Muzzle: vec(0, 1.3, 5), ShotSeq: 1})
	h.send("p3", matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: soldier, ShotSeq: 1})
	for i := 0; i < 3; i++ {
		h.shoot("host", soldier)
		h.advance(400 * time.Millisecond)
	}
	out := h.drain()
	intents := find(h, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, "p3", out, func() *matchpb.RobotFireIntent { return &matchpb.RobotFireIntent{} })
	if len(intents) != 1 || intents[0].TargetUserId != "" || intents[0].TargetSeat != 3 {
		t.Errorf("tir de robot désigné par siège : %v, erreurs %v", intents, errorsTo(h, "host", out))
	}
	damaged := find(h, matchpb.OpCode_OP_CODE_ROBOT_DAMAGED, "p2", out, func() *matchpb.RobotDamaged { return &matchpb.RobotDamaged{} })
	kills := find(h, matchpb.OpCode_OP_CODE_KILL_CONFIRMED, "p2", out, func() *matchpb.KillConfirmed { return &matchpb.KillConfirmed{} })
	if len(damaged) != 3 || damaged[0].BySeat != 1 || damaged[0].ByUserId != "" {
		t.Errorf("dégâts : %v", damaged)
	}
	if len(kills) != 1 || kills[0].BySeat != 1 || kills[0].ByUserId != "" ||
		!slices.Equal(kills[0].AssistSeats, []uint32{2, 3}) || len(kills[0].AssistUserIds) != 0 {
		t.Errorf("kill : %v", kills)
	}
	for _, update := range find(h, matchpb.OpCode_OP_CODE_SCORE_UPDATE, "host", out, func() *matchpb.ScoreUpdate { return &matchpb.ScoreUpdate{} }) {
		if update.UserId != "" || update.Seat == 0 {
			t.Errorf("ScoreUpdate : %v", update)
		}
	}
	h.s.members["p3"].life.damage(1000)
	h.stand("p2", 0, 4)
	h.advance(400 * time.Millisecond)
	downed := find(h, matchpb.OpCode_OP_CODE_DOWNED_STATE, "host", h.drain(), func() *matchpb.DownedState { return &matchpb.DownedState{} })
	if len(downed) == 0 || downed[len(downed)-1].Seat != 3 || downed[len(downed)-1].ReviverSeat != 2 || downed[len(downed)-1].ReviverUserId != "" || downed[len(downed)-1].UserId != "" {
		t.Errorf("mise à terre : %v", downed)
	}
}

// ADR 0010, point 4 : la position compacte compte pour les contrôles, comme position.
func TestCompactPlayerStateIsChecked(t *testing.T) {
	h := combat(t)
	h.send("p2", matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{
		PositionCm: &matchpb.CompactVec3{XCm: 120, YCm: 150, ZCm: -40}, YawCdeg: 9000, PitchCdeg: -500,
	})
	if pos := h.s.members["p2"].pos; pos == nil || pos.X != 1.2 || pos.Y != 1.5 || pos.Z != -0.4 {
		t.Fatalf("position retenue : %v", pos)
	}
	// Saut de 50 m dans la forme compacte : ignoré, comme dans la forme flottante.
	h.advance(100 * time.Millisecond)
	h.send("p2", matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{PositionCm: &matchpb.CompactVec3{XCm: 5000}})
	if pos := h.s.members["p2"].pos; pos.X != 1.2 {
		t.Errorf("saut retenu : %v", pos)
	}
	h.seq["p2"]++
	h.send("p2", matchpb.OpCode_OP_CODE_SHOT_CLAIM, &matchpb.ShotClaim{
		ShotSeq: h.seq["p2"], Weapon: matchpb.WeaponId_PISTOL, Origin: vec(50, 1.5, 0), Direction: vec(-1, 0, 0.1), RobotId: h.robotOf("SOLDIER"), Distance: 50,
	})
	if codes := errorsTo(h, "p2", h.drain()); !slices.Equal(codes, []string{ErrImplausible}) {
		t.Errorf("tir depuis la position refusée : %v", codes)
	}
}

// ADR 0010, point 5 : ClientFrame vaut un message 1 suivi d'un message 18.
func TestClientFrame(t *testing.T) {
	h := combat(t)
	robot := sortedKeys(h.s.robots)[0]
	pose := &matchpb.CompactRobotPose{RobotId: robot, Position: &matchpb.CompactVec3{XCm: 10, ZCm: 480}, State: matchpb.RobotState_AIMING, TargetSeat: 2}
	h.send("host", matchpb.OpCode_OP_CODE_CLIENT_FRAME, &matchpb.ClientFrame{
		State:  &matchpb.PlayerState{Tick: 9, PositionCm: &matchpb.CompactVec3{XCm: 30, YCm: 150}, InCover: true},
		Robots: &matchpb.CompactRobotSnapshot{Tick: 9, Robots: []*matchpb.CompactRobotPose{pose}},
	})
	host := h.s.members["host"]
	if host.pos.X != 0.3 || !host.life.cover || host.state.GetTick() != 9 || !proto.Equal(h.s.robots[robot].pose, pose) || h.s.hostTick != 9 {
		t.Errorf("trame de l'hôte : pose %v, robot %v", host.pos, h.s.robots[robot].pose)
	}
	h.send("p2", matchpb.OpCode_OP_CODE_CLIENT_FRAME, &matchpb.ClientFrame{
		State:  &matchpb.PlayerState{Tick: 4, PositionCm: &matchpb.CompactVec3{XCm: 310, YCm: 150}},
		Robots: &matchpb.CompactRobotSnapshot{Robots: []*matchpb.CompactRobotPose{{RobotId: robot}}},
	})
	if codes := errorsTo(h, "p2", h.drain()); !slices.Equal(codes, []string{ErrNotHost}) || h.s.members["p2"].pos.X != 3.1 || !proto.Equal(h.s.robots[robot].pose, pose) {
		t.Errorf("trame d'un autre que l'hôte : %v, pose %v", codes, h.s.members["p2"].pos)
	}
	h.advance(time.Second)
	h.s.Handle("p2", int64(matchpb.OpCode_OP_CODE_CLIENT_FRAME), []byte{0xff}, h.now)
	h.s.Handle("p2", 21, nil, h.now)
	if codes := errorsTo(h, "p2", h.drain()); !slices.Equal(codes, []string{ErrInvalidMessage, ErrInvalidMessage}) {
		t.Errorf("trame illisible et code inconnu : %v", codes)
	}
}
