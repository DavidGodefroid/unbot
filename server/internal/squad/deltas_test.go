package squad

import (
	"slices"
	"testing"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// viewer reconstruit, comme un client, les poses des coéquipiers et des robots à partir
// des ServerFrame, sans le code du serveur.
type viewer struct {
	seats  map[uint32]*matchpb.PlayerState
	robots map[uint32]*matchpb.CompactRobotPose
}

func newViewer() *viewer {
	return &viewer{seats: map[uint32]*matchpb.PlayerState{}, robots: map[uint32]*matchpb.CompactRobotPose{}}
}

func (v *viewer) apply(t *testing.T, f *matchpb.ServerFrame) {
	t.Helper()
	for _, p := range f.Players {
		v.seats[p.Seat] = proto.CloneOf(p)
	}
	for _, d := range f.PlayerDeltas {
		p := v.seats[d.Seat]
		if p == nil || p.PositionCm == nil {
			t.Fatalf("variation du siège %d sans pose compacte de base", d.Seat)
		}
		p.Tick += d.Dtick
		p.PositionCm = &matchpb.CompactVec3{XCm: p.PositionCm.XCm + d.DxCm, YCm: p.PositionCm.YCm + d.DyCm, ZCm: p.PositionCm.ZCm + d.DzCm}
		p.YawCdeg += d.DyawCdeg
		p.PitchCdeg += d.DpitchCdeg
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
	if len(f.Robots.GetDeltas()) > 0 && f.Robots.Full {
		t.Fatal("variations dans une trame complète")
	}
	for _, d := range f.Robots.GetDeltas() {
		r := v.robots[d.RobotId]
		if r == nil {
			t.Fatalf("variation du robot %d sans pose de base", d.RobotId)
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

// compactState est la pose compacte d'un coéquipier au pas i : il marche, tourne, change
// d'arme et de couverture.
func compactState(i int) *matchpb.PlayerState {
	return &matchpb.PlayerState{
		Tick: uint32(3 * i), PositionCm: &matchpb.CompactVec3{XCm: int32(300 + 7*i), YCm: 150 - int32(i%3), ZCm: int32(-5 * i)}, //nolint:gosec // petits entiers
		YawCdeg: int32(17900 + 450*i), PitchCdeg: int32(-300 + 25*i), Weapon: matchpb.WeaponId(i / 4 % 2), InCover: i%5 == 0, //nolint:gosec // petits entiers
	}
}

// ADR 0010, points 5 et 6 : une trame à chaque pas qui a du nouveau, avec les seuls
// PlayerState reçus depuis la trame précédente, en variation depuis la dernière pose de ce
// siège envoyée au même joueur ; pose absolue au premier envoi après une connexion, quand le
// tick recule et pour une pose non compacte. Le client reconstruit les poses à l'identique.
func TestPlayerDeltas(t *testing.T) {
	h := combat(t)
	h.advance(time.Second)
	h.drain()
	p3 := newViewer()
	var out []Outgoing
	for i := 0; i < 30; i++ {
		if i%3 != 2 { // 10 PlayerState par seconde dans un match à 15 Hz
			h.send("p2", matchpb.OpCode_OP_CODE_PLAYER_STATE, compactState(i))
		}
		h.advance(time.Second / TickRate)
		step := h.drain()
		out = append(out, step...)
		got := frames(h, "p3", step)
		if i%3 == 2 && len(got) != 0 {
			t.Fatalf("pas %d sans nouveau : %v", i, got)
		}
		for _, f := range got {
			p3.apply(t, f)
		}
		if want := compactState(i - i%3/2); !proto.Equal(p3.seats[2].PositionCm, want.PositionCm) || p3.seats[2].YawCdeg != want.YawCdeg ||
			p3.seats[2].PitchCdeg != want.PitchCdeg || p3.seats[2].Tick != want.Tick || p3.seats[2].Weapon != want.Weapon || p3.seats[2].InCover != want.InCover {
			t.Fatalf("pas %d : reconstruit %v, envoyé %v", i, p3.seats[2], want)
		}
	}
	got := frames(h, "p3", out)
	// La pose flottante de combat() ne sert pas de base : la première pose compacte part
	// entière, les suivantes en variations.
	if len(got) != 20 || len(got[0].Players) != 1 || len(got[1].Players) != 0 || len(got[1].PlayerDeltas) != 1 {
		t.Fatalf("%d trames en 30 pas, premières %v %v", len(got), got[0], got[1])
	}
	if ticks := []uint32{got[0].Tick, got[1].Tick, got[2].Tick}; ticks[1] != ticks[0]+1 || ticks[2] != ticks[0]+3 {
		t.Errorf("numéros de pas : %v", ticks)
	}
	if relayed := find(h, matchpb.OpCode_OP_CODE_PLAYER_STATE, "", out, func() *matchpb.PlayerState { return &matchpb.PlayerState{} }); len(relayed) != 0 {
		t.Errorf("%d PlayerState relayés un par un", len(relayed))
	}
	// Statut tenu par le serveur : la mise à terre part en variation, sans nouveau PlayerState.
	h.s.members["p2"].life.damage(1000)
	h.advance(time.Second / TickRate)
	if f := frames(h, "p3", h.drain()); len(f) != 1 || len(f[0].PlayerDeltas) != 1 || f[0].PlayerDeltas[0].GetStatus() != matchpb.PlayerStatus_DOWNED || f[0].PlayerDeltas[0].Dtick != 0 {
		t.Errorf("mise à terre : %v", f)
	}
	// Reconnexion de p3 : une pose absolue par siège connu.
	h.s.Disconnect("p3", h.now)
	h.s.Connect("p3", h.now)
	h.advance(time.Second / TickRate)
	if f := frames(h, "p3", h.drain()); len(f) != 1 || len(f[0].Players) != 2 || len(f[0].PlayerDeltas) != 0 {
		t.Errorf("après la reconnexion : %v", f)
	}
	// Tick qui recule (l'appli de p2 a redémarré) et pose flottante : poses absolues.
	for _, state := range []*matchpb.PlayerState{compactState(1), {Tick: 9, Position: vec(3, 1.5, 0)}, compactState(2)} {
		h.send("p2", matchpb.OpCode_OP_CODE_PLAYER_STATE, state)
		h.advance(time.Second / TickRate)
		if f := frames(h, "p3", h.drain()); len(f) != 1 || len(f[0].Players) != 1 || f[0].Players[0].Seat != 2 || len(f[0].PlayerDeltas) != 0 {
			t.Errorf("pose %v : %v", state, f)
		}
	}
}

// ADR 0010, point 6 : variations de robots de l'hôte appliquées par le serveur, recalculées
// pour chaque destinataire ; tous les robots toutes les 5 s et après une reprise ou une
// migration ; l'hôte ne reçoit pas les robots.
func TestRobotDeltas(t *testing.T) {
	h := combat(t)
	ids := sortedKeys(h.s.robots)
	h.advance(time.Second)
	h.s.Disconnect("p3", h.now) // p3 repart de zéro, comme le client de test
	h.s.Connect("p3", h.now)
	h.drain()
	p3 := newViewer()
	host := map[uint32]*matchpb.CompactRobotPose{} // ce que l'hôte a envoyé, par robot
	full, deltas := 0, 0
	for i := 0; i < 150; i++ { // 10 s à 15 Hz, robots envoyés 10 fois par seconde
		if i%3 != 2 {
			snapshot := &matchpb.CompactRobotSnapshot{Tick: uint32(2 * i)} //nolint:gosec // petit entier
			for k, id := range ids[:4] {
				pose := &matchpb.CompactRobotPose{RobotId: id, Position: &matchpb.CompactVec3{XCm: int32(k*100 + i), ZCm: 500 - int32(i%7)}, //nolint:gosec // petits entiers
					YawCdeg: int32(-17950 + 211*i), State: matchpb.RobotState(1 + i/20%4), TargetSeat: uint32(1 + i/10%3), AimProgress: uint32(i % 256)} //nolint:gosec // petits entiers
				if base := host[id]; base != nil && i%30 != 0 {
					snapshot.Deltas = append(snapshot.Deltas, robotDelta(base, pose))
				} else {
					snapshot.Robots = append(snapshot.Robots, pose)
				}
				host[id] = pose
			}
			h.send("host", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, snapshot)
		}
		h.advance(time.Second / TickRate)
		out := h.drain()
		if f := frames(h, "host", out); slices.ContainsFunc(f, func(f *matchpb.ServerFrame) bool { return f.Robots != nil }) {
			t.Fatalf("robots envoyés à l'hôte : %v", f)
		}
		for _, f := range frames(h, "p3", out) {
			if f.Robots.GetFull() {
				full++
			}
			deltas += len(f.Robots.GetDeltas())
			p3.apply(t, f)
		}
		for _, id := range ids {
			if !proto.Equal(p3.robots[id], h.s.robots[id].pose) || (host[id] != nil && !proto.Equal(h.s.robots[id].pose, host[id])) {
				t.Fatalf("pas %d, robot %d : reconstruit %v, serveur %v, hôte %v", i, id, p3.robots[id], h.s.robots[id].pose, host[id])
			}
		}
	}
	if full != 3 || deltas < 350 { // l'envoi complet de la reprise, puis un toutes les 5 s
		t.Errorf("%d trames complètes en 10 s (3 attendues), %d variations", full, deltas)
	}
	// Reprise de p3, migration : envoi complet ; reconnexion de l'hôte : ses variations sans
	// pose absolue sur la nouvelle connexion sont refusées.
	h.s.Disconnect("p3", h.now)
	h.s.Connect("p3", h.now)
	h.advance(time.Second / TickRate)
	if f := frames(h, "p3", h.drain()); len(f) != 1 || !f[0].Robots.GetFull() || len(f[0].Robots.Robots) != len(ids) {
		t.Errorf("après la reprise : %v", f)
	}
	h.s.Disconnect("host", h.now)
	h.advance(time.Second / TickRate)
	if f := frames(h, "p3", h.drain()); len(f) != 1 || !f[0].Robots.GetFull() {
		t.Errorf("après la migration : %v", f)
	}
	delta := &matchpb.CompactRobotSnapshot{Deltas: []*matchpb.RobotDelta{{RobotId: ids[0], DxCm: 50}}}
	before := proto.CloneOf(h.s.robots[ids[0]].pose)
	h.send("p2", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, delta)
	if codes := errorsTo(h, "p2", h.drain()); !slices.Equal(codes, []string{ErrInvalidMessage}) || !proto.Equal(before, h.s.robots[ids[0]].pose) {
		t.Errorf("variation du nouvel hôte sans pose absolue : %v", codes)
	}
	// Nouveau groupe, mêmes identifiants : poses absolues d'abord.
	h.s.enterScanning(h.now)
	h.send("p2", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 30})
	h.send("p2", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{Robots: []*matchpb.RobotPlacement{{RobotId: ids[0], Position: vec(1, 0, 1)}}})
	h.advance(time.Second / TickRate)
	if f := frames(h, "p3", h.drain()); len(f) != 1 || len(f[0].Robots.GetRobots()) != 1 || len(f[0].Robots.GetDeltas()) != 0 {
		t.Errorf("premier robot du groupe suivant : %v", f)
	}
}
