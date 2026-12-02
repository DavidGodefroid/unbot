package squad

import (
	"context"
	"database/sql"
	"encoding/json"
	"time"

	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/profile"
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
	queues    map[string][]Outgoing       // messages pas encore envoyés, par joueur
	closing   <-chan struct{}             // MatchTerminate : fermé à la fin du règlement
}

func (m *match) MatchInit(ctx context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, params map[string]any) (any, int, string) {
	id, _ := ctx.Value(runtime.RUNTIME_CTX_MATCH_ID).(string)
	creator, _ := params["creator"].(string)
	cellID, _ := params["cell"].(string)
	encoded, _ := params["state"].(string)
	name, _ := params["name"].(string)
	var state profile.State
	if err := json.Unmarshal([]byte(encoded), &state); err != nil || state.UserID != creator || creator == "" {
		return nil, 0, "" // Nakama refuse la création : rpc_create_squad échoue
	}
	return &matchState{squad: New(m.deps, id, creator, name, &state, cellID, m.now()), presences: map[string]runtime.Presence{}, queues: map[string][]Outgoing{}}, TickRate, matchLabel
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
	if st.closing != nil { // arrêt du serveur : le match finit quand le règlement est fait
		select {
		case <-st.closing:
			return nil
		default:
			return st
		}
	}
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

// MatchTerminate (arrêt du serveur) règle le groupe en cours tel qu'il est. Pendant le
// délai de grâce de Nakama (shutdown_grace_sec), le match reste ouvert jusqu'à la fin du
// règlement : le serveur ne s'arrête qu'une fois tous les matchs finis.
func (m *match) MatchTerminate(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, dispatcher runtime.MatchDispatcher, _ int64, state any, _ int) any {
	st := state.(*matchState)
	if st.closing = st.squad.Close(m.now()); st.closing == nil {
		st.closing = closed
	}
	st.flush(dispatcher)
	return st
}

// closed est un canal déjà fermé : aucun règlement à attendre.
var closed = func() chan struct{} { c := make(chan struct{}); close(c); return c }()

func (m *match) MatchSignal(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, _ runtime.MatchDispatcher, _ int64, state any, data string) (any, string) {
	st := state.(*matchState)
	return st, st.squad.Signal(data, m.now())
}

// maxSendsPerStep borne les messages envoyés à un joueur par pas du match : Nakama ferme
// le socket d'une session dont la file sortante dépasse socket.outgoing_queue_size (64 par
// défaut). Le surplus attend le pas suivant, dans l'ordre (ADR 0008, point 10).
const maxSendsPerStep = 32

// flush met les messages du match dans la file de chaque destinataire connecté, puis envoie
// au plus maxSendsPerStep messages de chaque file. Tout part en mode fiable : les
// ServerFrame portent des différences (ADR 0008, point 9).
func (st *matchState) flush(dispatcher runtime.MatchDispatcher) {
	for _, out := range st.squad.Drain() {
		to := out.To
		if to == nil {
			for _, id := range sortedKeys(st.presences) {
				if id != out.Except {
					to = append(to, id)
				}
			}
		}
		for _, id := range to {
			if st.presences[id] != nil {
				st.queues[id] = append(st.queues[id], out)
			}
		}
	}
	for _, id := range sortedKeys(st.queues) {
		p, queue := st.presences[id], st.queues[id]
		n := min(len(queue), maxSendsPerStep)
		for _, out := range queue[:n] {
			if p == nil {
				break
			}
			if err := dispatcher.BroadcastMessage(int64(out.Op), out.Data, []runtime.Presence{p}, nil, true); err != nil {
				st.squad.deps.Warn("match %s : envoi du code %d : %v", st.squad.id, out.Op, err)
			}
		}
		if p == nil || n == len(queue) {
			delete(st.queues, id)
		} else {
			st.queues[id] = queue[n:]
		}
	}
}
