package squad

import (
	"encoding/json"
	"fmt"
	"testing"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/progression"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

const matchID = "4f1c2a52-0000-4000-8000-000000000000.unbot"

var harnessStart = time.Date(2026, 12, 2, 12, 0, 0, 0, time.UTC)

// harness pilote un Squad sans Nakama : horloge à la main, messages encodés comme par
// les clients, sorties décodées.
type harness struct {
	t        *testing.T
	s        *Squad
	now      time.Time
	settled  []encounter.SquadWave
	left     []string      // joueurs dont la place s'est libérée (Deps.Left)
	settling chan struct{} // rendu par Settle : fermé quand le test le décide
	states   map[string]*profile.State
	seq      map[string]uint32
	random   uint64
	out      []Outgoing
}

func newHarness(t *testing.T) *harness {
	t.Helper()
	cfg := loadBalance(t)
	unlocks := map[string]int{}
	for name, weapon := range cfg.Weapons.Weapons {
		unlocks[name] = weapon.UnlockLevel
	}
	h := &harness{t: t, now: harnessStart, states: map[string]*profile.State{}, seq: map[string]uint32{}, settling: make(chan struct{})}
	deps := Deps{
		Config: cfg, Table: progression.New(cfg.Progression.XPPerLevelFactor, cfg.Progression.MaxLevel, unlocks), Rules: score.NewRules(cfg),
		Threat: func(string) int { return 2 },
		Left:   func(_, userID string) { h.left = append(h.left, userID) },
		Settle: func(wave encounter.SquadWave) <-chan struct{} { h.settled = append(h.settled, wave); return h.settling },
		Random: func() uint64 { h.random += 0x9e3779b97f4a7c15; return h.random ^ h.random>>29 },
		Warn:   func(format string, args ...any) { t.Logf(format, args...) },
	}
	h.s = New(deps, matchID, "host", h.state("host"), "", h.now)
	return h
}

// state rend l'état qui fait foi de userID, tel que les RPC le lisent.
func (h *harness) state(userID string) *profile.State {
	if state := h.states[userID]; state != nil {
		return state
	}
	return &profile.State{UserID: userID}
}

// signal envoie un signal au match et décode sa réponse.
func (h *harness) signal(op, userID, token string) SignalReply {
	data, _ := json.Marshal(signal{Op: op, UserID: userID, Token: token, State: h.state(userID)})
	var reply SignalReply
	if err := json.Unmarshal([]byte(h.s.Signal(string(data), h.now)), &reply); err != nil {
		h.t.Fatal(err)
	}
	return reply
}

// join réserve une place à chaque joueur avec un jeton de l'hôte, puis le connecte.
func (h *harness) join(users ...string) {
	h.t.Helper()
	for _, userID := range users {
		token := h.signal("token", "host", "").Token
		if reply := h.signal("join", userID, token); reply.Error != "" {
			h.t.Fatalf("join %s : %s", userID, reply.Error)
		}
		h.s.Connect(userID, h.now)
	}
}

// advance avance l'horloge par pas du match et rend faux si le match s'est fermé.
func (h *harness) advance(d time.Duration) bool {
	step := time.Second / TickRate
	for end := h.now.Add(d); h.now.Before(end); {
		h.now = h.now.Add(min(step, end.Sub(h.now)))
		if !h.s.Step(h.now) {
			return false
		}
	}
	return true
}

func (h *harness) send(userID string, op matchpb.OpCode, msg proto.Message) {
	data, err := proto.Marshal(msg)
	if err != nil {
		h.t.Fatal(err)
	}
	h.s.Handle(userID, int64(op), data, h.now)
}

// drain rend les messages envoyés depuis le dernier appel.
func (h *harness) drain() []Outgoing {
	h.out = append(h.out, h.s.Drain()...)
	out := h.out
	h.out = nil
	return out
}

// find décode les messages d'un code envoyés à userID ("" : peu importe le destinataire).
// Les événements du pas (3, 6, 7, 8, 13) sont lus dans les ServerFrame de userID.
func find[T proto.Message](h *harness, op matchpb.OpCode, userID string, out []Outgoing, factory func() T) []T {
	var found []T
	decode := func(data []byte) {
		msg := factory()
		if err := proto.Unmarshal(data, msg); err != nil {
			h.t.Fatal(err)
		}
		found = append(found, msg)
	}
	for _, o := range out {
		if userID != "" && (o.Except == userID || (o.To != nil && !contains(o.To, userID))) {
			continue
		}
		if o.Op == op {
			decode(o.Data)
		}
		if o.Op != matchpb.OpCode_OP_CODE_SERVER_FRAME || !frameEventOps[op] {
			continue
		}
		if userID == "" {
			h.t.Fatalf("événement %v cherché sans destinataire", op)
		}
		frame := &matchpb.ServerFrame{}
		if err := proto.Unmarshal(o.Data, frame); err != nil {
			h.t.Fatal(err)
		}
		for _, event := range eventsOf(frame, op) {
			data, _ := proto.Marshal(event)
			decode(data)
		}
	}
	return found
}

// eventsOf rend les événements d'un code portés par une trame.
func eventsOf(frame *matchpb.ServerFrame, op matchpb.OpCode) []proto.Message {
	var out []proto.Message
	add := func(n int, at func(int) proto.Message) {
		for i := 0; i < n; i++ {
			out = append(out, at(i))
		}
	}
	switch op {
	case matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT:
		add(len(frame.FireIntents), func(i int) proto.Message { return frame.FireIntents[i] })
	case matchpb.OpCode_OP_CODE_ROBOT_DAMAGED:
		add(len(frame.RobotsDamaged), func(i int) proto.Message { return frame.RobotsDamaged[i] })
	case matchpb.OpCode_OP_CODE_KILL_CONFIRMED:
		add(len(frame.Kills), func(i int) proto.Message { return frame.Kills[i] })
	case matchpb.OpCode_OP_CODE_SCORE_UPDATE:
		add(len(frame.Scores), func(i int) proto.Message { return frame.Scores[i] })
	case matchpb.OpCode_OP_CODE_DOWNED_STATE:
		add(len(frame.Downed), func(i int) proto.Message { return frame.Downed[i] })
	}
	return out
}

func contains(list []string, value string) bool {
	for _, item := range list {
		if item == value {
			return true
		}
	}
	return false
}

func errorsTo(h *harness, userID string, out []Outgoing) []string {
	var codes []string
	for _, e := range find(h, matchpb.OpCode_OP_CODE_MATCH_ERROR, userID, out, func() *matchpb.MatchError { return &matchpb.MatchError{} }) {
		codes = append(codes, e.Code)
	}
	return codes
}

func vec(x, y, z float32) *matchpb.Vec3 { return &matchpb.Vec3{X: x, Y: y, Z: z} }

// stand place userID debout en (x, z), téléphone à 1,5 m.
func (h *harness) stand(userID string, x, z float32) {
	h.send(userID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Position: vec(x, 1.5, z)})
}

// startWave mène l'escouade jusqu'au combat : surface de l'hôte, robots placés à 5 m du
// point (0, 0) et dans leur effet d'arrivée terminé.
func (h *harness) startWave(host string) {
	h.t.Helper()
	h.send(host, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 30})
	if h.s.Phase() != matchpb.MatchPhase_ENCOUNTER {
		h.t.Fatalf("phase %v après la surface", h.s.Phase())
	}
	report := &matchpb.PlacementReport{}
	for _, id := range sortedKeys(h.s.robots) {
		report.Robots = append(report.Robots, &matchpb.RobotPlacement{RobotId: id, Position: vec(0, 0, 5)})
	}
	h.send(host, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, report)
	h.advance(time.Second)
}

// shoot déclare un tir au pistolet, au point faible, de (0, 1.5, 0) vers le robot.
func (h *harness) shoot(userID string, robotID uint32) {
	h.seq[userID]++
	h.send(userID, matchpb.OpCode_OP_CODE_SHOT_CLAIM, &matchpb.ShotClaim{
		ShotSeq: h.seq[userID], Weapon: matchpb.WeaponId_PISTOL, Origin: vec(0, 1.5, 0), Direction: vec(0, 0, 1),
		RobotId: robotID, WeakPoint: true, Distance: 5,
	})
}

// killAll détruit tous les robots au pistolet, en respectant cadence et rechargement.
func (h *harness) killAll(userID string) {
	h.t.Helper()
	for _, id := range sortedKeys(h.s.robots) {
		for tries := 0; !h.s.robots[id].destroyed; tries++ {
			if tries > 40 {
				h.t.Fatalf("robot %d jamais détruit : %v", id, errorsTo(h, userID, h.drain()))
			}
			h.shoot(userID, id)
			for _, code := range errorsTo(h, userID, h.s.Drain()) {
				if code != ErrNoAmmo {
					h.t.Fatalf("tir refusé : %s", code)
				}
			}
			h.advance(400 * time.Millisecond)
		}
	}
}

func (h *harness) String() string { return fmt.Sprintf("phase %v, groupe %d", h.s.Phase(), h.s.Wave()) }
