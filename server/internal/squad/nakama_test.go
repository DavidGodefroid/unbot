package squad

import (
	"context"
	"encoding/json"
	"testing"
	"time"

	"github.com/heroiclabs/nakama-common/runtime"
	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

type presence struct{ user, session string }

func (p presence) GetHidden() bool                   { return false }
func (p presence) GetPersistence() bool              { return false }
func (p presence) GetUsername() string               { return p.user }
func (p presence) GetStatus() string                 { return "" }
func (p presence) GetReason() runtime.PresenceReason { return runtime.PresenceReasonUnknown }
func (p presence) GetUserId() string                 { return p.user }    //nolint:revive // nom imposé par Nakama
func (p presence) GetSessionId() string              { return p.session } //nolint:revive // nom imposé par Nakama
func (p presence) GetNodeId() string                 { return "unbot" }   //nolint:revive // nom imposé par Nakama

type data struct {
	presence
	op      int64
	payload []byte
}

func (d data) GetOpCode() int64      { return d.op }
func (d data) GetData() []byte       { return d.payload }
func (d data) GetReliable() bool     { return true }
func (d data) GetReceiveTime() int64 { return 0 }

type sent struct {
	op       int64
	to       []string
	reliable bool
}

type dispatcher struct {
	sent   []sent
	kicked []string
}

func (d *dispatcher) BroadcastMessage(op int64, _ []byte, to []runtime.Presence, _ runtime.Presence, reliable bool) error {
	var users []string
	for _, p := range to {
		users = append(users, p.GetUserId()+"/"+p.GetSessionId())
	}
	d.sent = append(d.sent, sent{op, users, reliable})
	return nil
}

func (d *dispatcher) BroadcastMessageDeferred(int64, []byte, []runtime.Presence, runtime.Presence, bool) error {
	return nil
}

func (d *dispatcher) MatchKick(presences []runtime.Presence) error {
	for _, p := range presences {
		d.kicked = append(d.kicked, p.GetSessionId())
	}
	return nil
}

func (d *dispatcher) MatchLabelUpdate(string) error { return nil }

func TestNakamaAdapter(t *testing.T) {
	h := newHarness(t)
	clock := h.now
	m := &match{deps: h.s.deps, now: func() time.Time { return clock }}
	ctx := context.WithValue(context.Background(), runtime.RUNTIME_CTX_MATCH_ID, matchID) //nolint:revive,staticcheck // clé imposée par Nakama
	if state, _, _ := m.MatchInit(ctx, nil, nil, nil, map[string]any{"creator": "host", "cell": ""}); state != nil {
		t.Error("match créé sans l'état du créateur")
	}
	state, rate, label := m.MatchInit(ctx, nil, nil, nil, map[string]any{"creator": "host", "cell": "", "state": `{"UserID":"host"}`})
	if rate != TickRate || label != matchLabel {
		t.Fatalf("init : %d, %q", rate, label)
	}
	d := &dispatcher{}
	if _, ok, _ := m.MatchJoinAttempt(ctx, nil, nil, nil, d, 0, state, presence{"stranger", "s0"}, nil); ok {
		t.Error("entrée sans place acceptée")
	}
	if _, ok, _ := m.MatchJoinAttempt(ctx, nil, nil, nil, d, 0, state, presence{"host", "s1"}, nil); !ok {
		t.Fatal("créateur refusé")
	}
	state = m.MatchJoin(ctx, nil, nil, nil, d, 0, state, []runtime.Presence{presence{"host", "s1"}})
	_, reply := m.MatchSignal(ctx, nil, nil, nil, d, 0, state, `{"op":"token","user_id":"host"}`)
	h.s = state.(*matchState).squad
	var token SignalReply
	if err := json.Unmarshal([]byte(reply), &token); err != nil || MatchIDOfToken(token.Token) != matchID {
		t.Fatalf("jeton : %s", reply)
	}
	if got := h.s.Signal(`{"op":"join","user_id":"p2","token":"`+token.Token+`","state":{"UserID":"p2"}}`, clock); got != "{}" {
		t.Fatalf("entrée : %s", got)
	}
	state = m.MatchJoin(ctx, nil, nil, nil, d, 0, state, []runtime.Presence{presence{"p2", "s2"}, presence{"p2", "s3"}})
	if len(d.kicked) != 1 || d.kicked[0] != "s2" {
		t.Errorf("seconde session du même joueur : expulsées %v", d.kicked)
	}
	d.sent = nil
	payload, _ := proto.Marshal(&matchpb.PlayerState{Position: vec(1, 1.5, 0)})
	messages := []runtime.MatchData{
		data{presence{"p2", "s3"}, int64(matchpb.OpCode_OP_CODE_PLAYER_STATE), payload},
		data{presence{"p2", "s2"}, int64(matchpb.OpCode_OP_CODE_PLAYER_STATE), payload}, // ancienne session : ignorée
	}
	clock = clock.Add(time.Second)
	if state = m.MatchLoop(ctx, nil, nil, nil, d, 1, state, messages); state == nil {
		t.Fatal("match fermé")
	}
	frames := 0
	for _, s := range d.sent {
		switch s.op {
		case int64(matchpb.OpCode_OP_CODE_PLAYER_STATE):
			t.Errorf("PlayerState relayé un par un : %+v", s)
		case int64(matchpb.OpCode_OP_CODE_SERVER_FRAME):
			frames++
			if !s.reliable || len(s.to) != 1 {
				t.Errorf("ServerFrame : %+v", s)
			}
		}
	}
	if frames != 2 {
		t.Errorf("%d ServerFrame, un par joueur attendu", frames)
	}
	// Au plus maxSendsPerStep messages par joueur et par pas ; le reste suit, dans l'ordre.
	d.sent = nil
	for i := 0; i < 2*maxSendsPerStep+5; i++ {
		h.s.send(matchpb.OpCode_OP_CODE_COLOC_SAMPLE, &matchpb.ColocSample{ServerTimeMs: uint64(i)}, []string{"host"}, "")
	}
	for step, want := range []int{maxSendsPerStep, maxSendsPerStep, 5} {
		before := len(d.sent)
		state.(*matchState).flush(d)
		if got := len(d.sent) - before; got != want {
			t.Errorf("pas %d : %d messages envoyés, attendu %d", step, got, want)
		}
	}
	// Départ d'une ancienne session : sans effet ; de la session courante : déconnexion.
	m.MatchLeave(ctx, nil, nil, nil, d, 2, state, []runtime.Presence{presence{"p2", "s2"}})
	m.MatchLeave(ctx, nil, nil, nil, d, 2, state, []runtime.Presence{presence{"host", "s1"}})
	if h.s.Host() != "p2" {
		t.Errorf("hôte après le départ : %q", h.s.Host())
	}
	m.MatchLeave(ctx, nil, nil, nil, d, 2, state, []runtime.Presence{presence{"p2", "s3"}})
	m.MatchTerminate(ctx, nil, nil, nil, d, 3, state, 0)
	clock = clock.Add(emptyClose)
	if m.MatchLoop(ctx, nil, nil, nil, d, 4, state, nil) != nil {
		t.Error("le match vide depuis 60 s doit se fermer")
	}
}

// Relecture, N7 : à l'arrêt du serveur, MatchTerminate règle le groupe en cours et le match
// ne se ferme qu'à la fin du règlement, dans le délai de grâce de Nakama.
func TestTerminateWaitsForSettlement(t *testing.T) {
	h := combat(t)
	m := &match{deps: h.s.deps, now: func() time.Time { return h.now }}
	st := &matchState{squad: h.s, presences: map[string]runtime.Presence{}, queues: map[string][]Outgoing{}}
	d := &dispatcher{}
	m.MatchTerminate(context.Background(), nil, nil, nil, d, 0, st, 20)
	if len(h.settled) != 1 || h.settled[0].Destroyed || len(h.settled[0].Players) != 3 {
		t.Fatalf("règlement à l'arrêt : %+v", h.settled)
	}
	for tick := int64(1); tick < 3; tick++ {
		if m.MatchLoop(context.Background(), nil, nil, nil, d, tick, st, nil) == nil {
			t.Fatal("match fermé avant la fin du règlement")
		}
	}
	close(h.settling)
	if m.MatchLoop(context.Background(), nil, nil, nil, d, 3, st, nil) != nil || len(h.settled) != 1 {
		t.Error("le match doit se fermer une fois le règlement fait, sans régler deux fois")
	}
}
