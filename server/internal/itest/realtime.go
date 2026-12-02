//go:build integration

package itest

import (
	"context"
	"errors"
	"fmt"
	"maps"
	"net/http"
	"strings"
	"sync"
	"time"

	"github.com/gorilla/websocket"
	"github.com/heroiclabs/nakama-common/rtapi"
	"google.golang.org/protobuf/proto"
)

// Realtime est un client simulé sur le socket temps réel de Nakama, en Protobuf, comme le
// SDK du téléphone : il rejoint un match, y envoie des messages et garde ceux qu'il reçoit.
type Realtime struct {
	UserID string
	conn   *websocket.Conn
	write  sync.Mutex
	mu     sync.Mutex
	cid    int
	acks   map[string]chan *rtapi.Envelope
	data   []*rtapi.MatchData
	at     []time.Time // heure d'arrivée de chaque message de data
	closed chan struct{}
	// Octets de charge utile WebSocket reçus et envoyés, par code d'opération de match (0 :
	// message qui n'est pas une donnée de match).
	bytesIn, bytesOut map[int64]int
}

// Connect ouvre le socket temps réel de la session (format Protobuf).
func (n *Nakama) Connect(session *Session) (*Realtime, error) {
	url := strings.Replace(n.BaseURL, "http://", "ws://", 1) + "/ws?format=protobuf&status=false"
	header := http.Header{"Authorization": []string{session.bearer}}
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	conn, resp, err := websocket.DefaultDialer.DialContext(ctx, url, header)
	if resp != nil {
		_ = resp.Body.Close()
	}
	if err != nil {
		return nil, fmt.Errorf("socket : %w", err)
	}
	r := &Realtime{
		UserID: session.UserID, conn: conn, acks: map[string]chan *rtapi.Envelope{}, closed: make(chan struct{}),
		bytesIn: map[int64]int{}, bytesOut: map[int64]int{},
	}
	go r.read()
	return r, nil
}

func (r *Realtime) read() {
	defer close(r.closed)
	for {
		_, raw, err := r.conn.ReadMessage()
		if err != nil {
			return
		}
		envelope := &rtapi.Envelope{}
		if proto.Unmarshal(raw, envelope) != nil {
			continue
		}
		r.mu.Lock()
		r.bytesIn[envelope.GetMatchData().GetOpCode()] += len(raw)
		if data := envelope.GetMatchData(); data != nil {
			r.data, r.at = append(r.data, data), append(r.at, time.Now())
		} else if ack := r.acks[envelope.GetCid()]; ack != nil {
			ack <- envelope
		}
		r.mu.Unlock()
	}
}

func (r *Realtime) send(envelope *rtapi.Envelope) error {
	raw, err := proto.Marshal(envelope)
	if err != nil {
		return err
	}
	r.mu.Lock()
	r.bytesOut[envelope.GetMatchDataSend().GetOpCode()] += len(raw)
	r.mu.Unlock()
	r.write.Lock()
	defer r.write.Unlock()
	return r.conn.WriteMessage(websocket.BinaryMessage, raw)
}

// Join rejoint le match ; l'erreur porte le refus de Nakama ou du match.
func (r *Realtime) Join(matchID string) error {
	_, err := r.Request(&rtapi.Envelope{Message: &rtapi.Envelope_MatchJoin{MatchJoin: &rtapi.MatchJoin{Id: &rtapi.MatchJoin_MatchId{MatchId: matchID}}}})
	return err
}

// Request envoie un message avec un identifiant de corrélation et attend la réponse ;
// une réponse d'erreur est rendue en erreur, avec son message.
func (r *Realtime) Request(envelope *rtapi.Envelope) (*rtapi.Envelope, error) {
	r.mu.Lock()
	r.cid++
	envelope.Cid = fmt.Sprint(r.cid)
	ack := make(chan *rtapi.Envelope, 1)
	r.acks[envelope.Cid] = ack
	r.mu.Unlock()
	if err := r.send(envelope); err != nil {
		return nil, err
	}
	select {
	case reply := <-ack:
		if e := reply.GetError(); e != nil {
			return reply, errors.New(e.GetMessage())
		}
		return reply, nil
	case <-time.After(10 * time.Second):
		return nil, errors.New("pas de réponse du socket")
	}
}

// Send envoie un message de match, en mode fiable.
func (r *Realtime) Send(matchID string, op int64, msg proto.Message) error {
	return r.SendMode(matchID, op, msg, true)
}

// SendMode envoie un message de match ; les états partent avec reliable à faux (ADR 0010,
// point 1), ce qui retire 2 octets de l'enveloppe.
func (r *Realtime) SendMode(matchID string, op int64, msg proto.Message, reliable bool) error {
	data, err := proto.Marshal(msg)
	if err != nil {
		return err
	}
	return r.send(&rtapi.Envelope{Message: &rtapi.Envelope_MatchDataSend{MatchDataSend: &rtapi.MatchDataSend{MatchId: matchID, OpCode: op, Data: data, Reliable: reliable}}})
}

// Received rend une copie des messages de match reçus jusqu'ici.
func (r *Realtime) Received() []*rtapi.MatchData {
	data, _ := r.ReceivedAt()
	return data
}

// ReceivedAt rend une copie des messages de match reçus jusqu'ici et de leur heure d'arrivée.
func (r *Realtime) ReceivedAt() ([]*rtapi.MatchData, []time.Time) {
	r.mu.Lock()
	defer r.mu.Unlock()
	return append([]*rtapi.MatchData(nil), r.data...), append([]time.Time(nil), r.at...)
}

// Traffic rend une copie des octets reçus et envoyés jusqu'ici, par code d'opération.
func (r *Realtime) Traffic() (in, out map[int64]int) {
	r.mu.Lock()
	defer r.mu.Unlock()
	return maps.Clone(r.bytesIn), maps.Clone(r.bytesOut)
}

// Closed dit si le socket est fermé, par le serveur ou par Close.
func (r *Realtime) Closed() bool {
	select {
	case <-r.closed:
		return true
	default:
		return false
	}
}

// Close ferme le socket, comme un téléphone qui perd le réseau.
func (r *Realtime) Close() {
	_ = r.conn.Close()
	<-r.closed
}
