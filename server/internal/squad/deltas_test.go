package squad

import (
	"testing"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// viewer reconstruit, comme un client, les poses des coéquipiers et des robots à partir
// des ServerFrame, sans le code du serveur.
type viewer struct {
	seats map[uint32]*matchpb.PlayerState
}

func newViewer() *viewer {
	return &viewer{seats: map[uint32]*matchpb.PlayerState{}}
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
