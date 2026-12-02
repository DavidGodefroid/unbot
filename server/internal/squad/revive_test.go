package squad

import (
	"slices"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
)

// robotShoots fait tirer un robot de l'hôte sur target, qui déclare le tir non bloqué.
func (h *harness) robotShoots(robotID uint32, target string, seq uint32) {
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: robotID, TargetUserId: target, Muzzle: vec(0, 1.3, 5), ShotSeq: seq})
	h.send(target, matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: robotID, ShotSeq: seq})
}

func downedStates(h *harness, out []Outgoing) []*matchpb.DownedState {
	return find(h, matchpb.OpCode_OP_CODE_DOWNED_STATE, "host", out, func() *matchpb.DownedState { return &matchpb.DownedState{} })
}

// Tirs de robots appliqués par le serveur sur DamageReport ; à terre ; relève calculée
// depuis les PlayerState : à moins de 2 m tenus 3 s ; DownedState à 5 Hz.
func TestRobotFireDownedAndRevive(t *testing.T) {
	h := combat(t)
	soldier := h.robotOf("SOLDIER")
	h.send("p2", matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: soldier, TargetUserId: "p3", ShotSeq: 1})
	h.send("p3", matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: soldier, ShotSeq: 99})
	out := h.drain()
	if a, b := errorsTo(h, "p2", out), errorsTo(h, "p3", out); !slices.Equal(a, []string{ErrNotHost}) || !slices.Equal(b, []string{ErrUnknownShot}) {
		t.Errorf("intention d'un autre que l'hôte : %v ; rapport sans tir : %v", a, b)
	}
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: soldier, TargetUserId: "p3", ShotSeq: 1})
	h.send("p3", matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: soldier, ShotSeq: 1, Blocked: true})
	if h.s.members["p3"].life.points() != 100 {
		t.Fatal("un tir bloqué ne blesse pas")
	}
	for seq := uint32(2); h.s.members["p3"].life.status == matchpb.PlayerStatus_ALIVE; seq++ {
		h.advance(3700 * time.Millisecond) // pause entre deux rafales et temps de visée
		h.robotShoots(soldier, "p3", seq)
	}
	if seq := h.s.members["p3"].life; seq.points() != 0 {
		t.Fatal("à terre avec de la vie")
	}
	h.advance(time.Second / TickRate) // les intentions partent dans la trame du pas
	intents := find(h, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, "p3", h.drain(), func() *matchpb.RobotFireIntent { return &matchpb.RobotFireIntent{} })
	if len(intents) != 18 { // 17 balles de 6 dégâts, plus le tir bloqué
		t.Errorf("%d intentions relayées à la cible", len(intents))
	}
	h.robotShoots(soldier, "p3", 100)
	if codes := errorsTo(h, "host", h.drain()); !slices.Equal(codes, []string{ErrNotAlive}) {
		t.Errorf("un joueur à terre n'est pas visé : %v", codes)
	}
	// p2 s'approche à 1,5 m de p3 (en (0, 3)) : relève au bout de 3 s.
	h.stand("p2", 0, 4.5)
	h.advance(2 * time.Second)
	states := downedStates(h, h.drain())
	if len(states) < 9 || len(states) > 11 || states[len(states)-1].ReviverSeat != 2 || states[len(states)-1].ReviveProgress < 0.6 {
		t.Fatalf("DownedState pendant 2 s : %d messages, dernier %v", len(states), states[len(states)-1])
	}
	h.advance(1100 * time.Millisecond)
	if p3 := h.s.members["p3"].life; !p3.canPlay() || p3.points() != 50 {
		t.Fatalf("relève : %v, vie %d", p3.status, p3.points())
	}
	// PlayerState transmis dans ServerFrame avec le statut du serveur et le siège.
	h.drain()
	h.send("p3", matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Position: vec(0, 1.5, 3), Status: matchpb.PlayerStatus_DOWNED})
	h.advance(100 * time.Millisecond)
	f := frames(h, "host", h.drain())
	if len(f) != 1 || !slices.ContainsFunc(f[0].Players, func(p *matchpb.PlayerState) bool {
		return p.Seat == 3 && p.Status == matchpb.PlayerStatus_ALIVE && p.Position.GetZ() == 3
	}) {
		t.Errorf("PlayerState transmis : %v", f)
	}
}

func TestDownedWithoutReviveDies(t *testing.T) {
	h := combat(t)
	h.s.members["p2"].streak.Kills, h.s.members["p2"].streak.Score = 3, 90
	h.s.members["p2"].life.damage(100)
	h.stand("p2", 30, 30)
	h.advance(46 * time.Second)
	if p2 := h.s.members["p2"]; p2.life.status != matchpb.PlayerStatus_RECOVERING || p2.streak.Score != 0 {
		t.Fatalf("après 45 s à terre : %v, série %+v", p2.life.status, p2.streak)
	}
	if events := h.s.log.events["p2"]; !slices.Equal(events, []encounter.SquadEvent{{Kind: encounter.SquadDied}}) {
		t.Errorf("événements : %v", events)
	}
	h.advance(60 * time.Second)
	if p2 := h.s.members["p2"]; !p2.life.canPlay() || p2.life.points() != 100 {
		t.Errorf("fin de la récupération : %v", p2.life.status)
	}
}

func TestPickupHasASingleWinner(t *testing.T) {
	h := combat(t)
	h.s.members["p2"].life.damage(50)
	report := &matchpb.PlacementReport{Pickups: []*matchpb.Pickup{{PickupId: 7, Type: matchpb.PickupType_MEDKIT, Position: vec(0.5, 0, 0.5)}}}
	h.send("host", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, report)
	report.Pickups[0].PickupId = 8
	h.send("host", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, report)
	if codes := errorsTo(h, "host", h.drain()); !slices.Equal(codes, []string{ErrPlacementRefused}) || len(h.s.pickups) != 1 {
		t.Fatalf("deuxième trousse : %v", codes)
	}
	h.send("host", matchpb.OpCode_OP_CODE_PICKUP_CLAIM, &matchpb.PickupClaim{PickupId: 7})
	h.send("p2", matchpb.OpCode_OP_CODE_PICKUP_CLAIM, &matchpb.PickupClaim{PickupId: 7})
	h.send("p3", matchpb.OpCode_OP_CODE_PICKUP_CLAIM, &matchpb.PickupClaim{PickupId: 7})
	out := h.drain()
	granted := find(h, matchpb.OpCode_OP_CODE_PICKUP_GRANTED, "p3", out, func() *matchpb.PickupGranted { return &matchpb.PickupGranted{} })
	if len(granted) != 1 || granted[0].Seat != 2 || granted[0].UserId != "" || h.s.members["p2"].life.points() != 100 {
		t.Fatalf("ramassage : %v", granted)
	}
	if a, b := errorsTo(h, "host", out), errorsTo(h, "p3", out); !slices.Equal(a, []string{ErrPickupRefused}) || !slices.Equal(b, []string{ErrUnknownPickup}) {
		t.Errorf("vie pleine : %v ; déjà pris : %v", a, b)
	}
}

func TestRateLimitAndRelays(t *testing.T) {
	h := combat(t)
	h.send("p2", matchpb.OpCode_OP_CODE_COLOC_SAMPLE, &matchpb.ColocSample{FromUserId: "host", Still: true})
	samples := find(h, matchpb.OpCode_OP_CODE_COLOC_SAMPLE, "host", h.drain(), func() *matchpb.ColocSample { return &matchpb.ColocSample{} })
	if len(samples) != 1 || samples[0].FromUserId != "p2" || samples[0].ServerTimeMs == 0 {
		t.Fatalf("colocalisation relayée : %v", samples)
	}
	h.s.Handle("p2", int64(matchpb.OpCode_OP_CODE_KILL_CONFIRMED), nil, h.now)
	h.s.Handle("p2", int64(matchpb.OpCode_OP_CODE_PLAYER_STATE), []byte{0xff}, h.now)
	if codes := errorsTo(h, "p2", h.drain()); !slices.Equal(codes, []string{ErrInvalidMessage, ErrInvalidMessage}) {
		t.Errorf("messages refusés : %v", codes)
	}
	// Messages d'état : jamais relayés un par un, hors de la limite de débit ; refus signalés
	// une fois par seconde (ADR 0008, point 10).
	h.advance(time.Second)
	h.drain()
	for i := 0; i < 200; i++ {
		h.stand("p2", 1, 0)
		h.send("p2", matchpb.OpCode_OP_CODE_COMPACT_ROBOT_SNAPSHOT, &matchpb.CompactRobotSnapshot{})
	}
	out := h.drain()
	if codes := errorsTo(h, "p2", out); !slices.Equal(codes, []string{ErrNotHost}) || len(find(h, matchpb.OpCode_OP_CODE_PLAYER_STATE, "", out, func() *matchpb.PlayerState { return &matchpb.PlayerState{} })) != 0 {
		t.Errorf("400 messages d'état d'un coup : %v", codes)
	}
	// Messages d'événement : msgBurst relayés, puis un seul RATE_LIMITED.
	h.advance(time.Second)
	h.drain()
	for i := 0; i < 200; i++ {
		h.send("p2", matchpb.OpCode_OP_CODE_COLOC_SAMPLE, &matchpb.ColocSample{})
	}
	out = h.drain()
	relayed := find(h, matchpb.OpCode_OP_CODE_COLOC_SAMPLE, "host", out, func() *matchpb.ColocSample { return &matchpb.ColocSample{} })
	if codes := errorsTo(h, "p2", out); !slices.Equal(codes, []string{ErrRateLimited}) || len(relayed) != msgBurst {
		t.Errorf("200 événements d'un coup : %d relayés, %v", len(relayed), codes)
	}
}
