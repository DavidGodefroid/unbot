package squad

import (
	"context"
	"database/sql"
	"time"

	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// matchLabel est le libellé du match dans Nakama : rien de personnel, il est listable.
const matchLabel = `{"kind":"squad"}`

// NewMatch rend la fabrique du match autoritaire, à passer à Initializer.RegisterMatch.
func NewMatch(deps Deps) func(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule) (runtime.Match, error) {
	return func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule) (runtime.Match, error) {
		return &match{deps: deps, now: time.Now}, nil
	}
}

// match adapte Squad à l'interface runtime.Match de Nakama : présences, horloge, envoi.
type match struct {
	deps Deps
	now  func() time.Time
}

// matchState est l'état que Nakama repasse à chaque appel du match.
type matchState struct {
	squad     *Squad
	presences map[string]runtime.Presence // présence courante de chaque joueur connecté
}

func (m *match) MatchInit(ctx context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, params map[string]any) (any, int, string) {
	id, _ := ctx.Value(runtime.RUNTIME_CTX_MATCH_ID).(string)
	creator, _ := params["creator"].(string)
	cellID, _ := params["cell"].(string)
	return &matchState{squad: New(m.deps, id, creator, cellID, m.now()), presences: map[string]runtime.Presence{}}, TickRate, matchLabel
}

func (m *match) MatchJoinAttempt(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, _ runtime.MatchDispatcher, _ int64, state any, presence runtime.Presence, _ map[string]string) (any, bool, string) {
	st := state.(*matchState)
	if !st.squad.CanJoin(presence.GetUserId()) {
		return st, false, "pas de place dans cette escouade : passer par rpc_join_squad"
	}
	return st, true, ""
}

// MatchJoin connecte les joueurs. Une deuxième session du même joueur remplace la
// première, qui est expulsée.
func (m *match) MatchJoin(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, dispatcher runtime.MatchDispatcher, _ int64, state any, presences []runtime.Presence) any {
	st := state.(*matchState)
	now := m.now()
	for _, p := range presences {
		if old := st.presences[p.GetUserId()]; old != nil && old.GetSessionId() != p.GetSessionId() {
			_ = dispatcher.MatchKick([]runtime.Presence{old})
		}
		st.presences[p.GetUserId()] = p
		st.squad.Connect(p.GetUserId(), now)
	}
	st.flush(dispatcher)
	return st
}

func (m *match) MatchLeave(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, dispatcher runtime.MatchDispatcher, _ int64, state any, presences []runtime.Presence) any {
	st := state.(*matchState)
	for _, p := range presences {
		if current := st.presences[p.GetUserId()]; current != nil && current.GetSessionId() == p.GetSessionId() {
			delete(st.presences, p.GetUserId())
			st.squad.Disconnect(p.GetUserId(), m.now())
		}
	}
	st.flush(dispatcher)
	return st
}

// MatchLoop traite les messages du pas puis avance le match ; nil ferme le match.
func (m *match) MatchLoop(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, dispatcher runtime.MatchDispatcher, _ int64, state any, messages []runtime.MatchData) any {
	st := state.(*matchState)
	now := m.now()
	for _, msg := range messages {
		if current := st.presences[msg.GetUserId()]; current != nil && current.GetSessionId() == msg.GetSessionId() {
			st.squad.Handle(msg.GetUserId(), msg.GetOpCode(), msg.GetData(), now)
		}
	}
	alive := st.squad.Step(now)
	st.flush(dispatcher)
	if !alive {
		return nil
	}
	return st
}

// MatchTerminate (arrêt du serveur) règle le groupe en cours tel qu'il est.
func (m *match) MatchTerminate(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, dispatcher runtime.MatchDispatcher, _ int64, state any, _ int) any {
	st := state.(*matchState)
	st.squad.Close(m.now())
	st.flush(dispatcher)
	return st
}

func (m *match) MatchSignal(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, _ runtime.MatchDispatcher, _ int64, state any, data string) (any, string) {
	st := state.(*matchState)
	return st, st.squad.Signal(data, m.now())
}

// flush envoie les messages du match à leurs destinataires connectés. Les états à 10 Hz
// (PlayerState, RobotSnapshot) partent sans garantie de livraison : le suivant les remplace.
func (st *matchState) flush(dispatcher runtime.MatchDispatcher) {
	for _, out := range st.squad.Drain() {
		var to []runtime.Presence
		if out.To != nil {
			for _, id := range out.To {
				if p := st.presences[id]; p != nil {
					to = append(to, p)
				}
			}
		} else {
			for _, id := range sortedKeys(st.presences) {
				if id != out.Except {
					to = append(to, st.presences[id])
				}
			}
		}
		if len(to) == 0 {
			continue
		}
		reliable := out.Op != matchpb.OpCode_OP_CODE_PLAYER_STATE && out.Op != matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT
		if err := dispatcher.BroadcastMessage(int64(out.Op), out.Data, to, nil, reliable); err != nil {
			st.squad.deps.Warn("match %s : envoi du code %d : %v", st.squad.id, out.Op, err)
		}
	}
}
