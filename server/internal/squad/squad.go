package squad

import (
	"encoding/base64"
	"encoding/binary"
	"encoding/json"
	"slices"
	"sync/atomic"
	"time"

	"google.golang.org/protobuf/proto"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/progression"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// Durées de la section 5 et de l'annexe D (protocole du match, pas des réglages de jeu).
const (
	TickRate     = 15               // pas du match autoritaire par seconde
	JoinTokenTTL = 2 * time.Minute  // validité d'un jeton d'entrée
	seatHold     = 30 * time.Second // place gardée après une déconnexion
	emptyClose   = 60 * time.Second // fermeture du match sans joueur connecté

	expiredTokenMemory = time.Hour // durée pendant laquelle un jeton échu est reconnu
)

// Limite de débit des messages d'événement d'un joueur (ADR 0008, point 10) : l'hôte tire
// au fusil d'assaut (9 tirs/s) et fait tirer ses robots ; une rafale relayée tient dans la
// moitié de la file sortante d'un coéquipier (maxSendsPerStep).
const (
	msgRatePerS = 30.0
	msgBurst    = 30.0
)

// Deps porte ce dont le match a besoin hors de lui-même.
type Deps struct {
	Config *balance.Config
	Table  *progression.Table
	Rules  score.Rules
	// Threat rend le niveau de menace de la cellule ("" : localisation refusée). Jamais
	// appelé dans la boucle du match : à sa création (MatchInit, appelé par le RPC), puis
	// en tâche de fond à chaque entrée en SCANNING. L'état des joueurs vient des RPC.
	Threat func(cell string) int
	// Left signale qu'un joueur n'a plus de place dans le match matchID (Service.Forget).
	Left func(matchID, userID string)
	// Settle règle un groupe terminé (encounter.Service.SettleSquad). Appelé dans la boucle
	// du match : il ne doit pas la bloquer.
	// Le canal rendu se ferme à la fin du règlement, réussi ou non.
	Settle func(encounter.SquadWave) <-chan struct{}
	// Random rend 64 bits imprévisibles : graines, jetons, délais entre deux groupes.
	Random func() uint64
	// Warn journalise ce qui demande l'attention de l'exploitant.
	Warn func(format string, args ...any)
}

// Outgoing est un message à envoyer : To nil désigne tous les joueurs connectés, sauf Except.
type Outgoing struct {
	Op     matchpb.OpCode
	Data   []byte
	To     []string
	Except string
}

// member est un joueur qui a une place dans l'escouade, connecté ou non.
type member struct {
	userID        string
	displayName   string         // pseudonyme filtré (ADR 0013, 0015), lu par le RPC ; vide s'il est inconnu
	reservedUntil time.Time      // place libérée à cette date sans connexion : échéance du jeton
	initial       *profile.State // état qui fait foi, lu par le RPC avant l'entrée
	connected     bool
	everConnected bool
	leftAt        time.Time
	life          *life
	arsenal       *arsenal
	streak        score.Streak
	xp            int64
	pos           *matchpb.Vec3 // dernière position plausible (moveTo)
	posAt         time.Time
	weapon        string
	lastShotSeq   uint32
	shot          bool // un ShotClaim a déjà été admis : lastShotSeq a un sens
	tokens        float64
	refilled      time.Time
	warned        time.Time // dernier MatchError RATE_LIMITED envoyé
	stateWarned   time.Time // dernier MatchError d'un message d'état
	lastScore     time.Time // dernier ScoreUpdate de régénération
	shownHealth   int32
	// ServerFrame (ADR 0008, point 9 ; ADR 0010) : siège stable, dernier PlayerState, reçu
	// depuis la trame précédente ; robots complets à envoyer ; envois à ce joueur (serverframe.go).
	seat         uint32
	state        *matchpb.PlayerState
	stateChanged bool
	needFull     bool
	sentSeats    map[uint32]*seatPose
	sentRobots   map[uint32]*matchpb.CompactRobotPose
	// departed : place libérée pendant une mise à terre ; la mise à terre se résout quand
	// même, relève ou mort (ADR 0008, point 7), puis le joueur est retiré.
	departed bool
}

// Squad est l'état d'un match d'escouade. Toutes ses méthodes sont appelées par la seule
// boucle du match : aucun verrou.
type Squad struct {
	deps       Deps
	id, cell   string
	phase      matchpb.MatchPhase
	wave       uint32
	host       string
	hosted     bool // un hôte a déjà été désigné : tout changement est une migration
	members    map[string]*member
	order      []string // places, de la plus ancienne à la plus récente
	tokens     map[string]*joinToken
	emptySince time.Time
	lastStep   time.Time
	out        []Outgoing
	// waves garde les WaveState jusqu'à Drain : ils partent après les ServerFrame du pas,
	// qui portent ses derniers événements et les dernières poses des robots (issue #20).
	waves []Outgoing
	// pending garde les événements survenus hors d'un groupe (mort pendant l'entracte) :
	// ils sont réglés avec le groupe suivant, ou seuls à la fermeture du match.
	pending map[string][]encounter.SquadEvent
	// ServerFrame : rang du pas, dernier tick de l'hôte, prochain envoi complet des robots,
	// événements du pas.
	frame, hostTick uint32
	// hostHeard : dernier message de l'hôte portant des robots, entrée en ENCOUNTER ou
	// désignation de l'hôte (hostRobotsTimeout).
	hostHeard time.Time
	nextFull  time.Time
	events    []frameEvent
	// rosterDirty : les sièges, leur connexion ou l'hôte ont changé ; SquadRoster part avec
	// les prochains messages (Drain), à tous (ADR 0010, point 2).
	rosterDirty bool
	threat      atomic.Int64 // menace de la cellule, relue hors de la boucle
	*encounterState
}

// New crée le match id, ouvert par creator, de pseudonyme name et d'état state, dans cell, en
// LOBBY. Appelé hors de la boucle du match (MatchInit), il lit la menace de la cellule.
func New(deps Deps, id, creator, name string, state *profile.State, cell string, now time.Time) *Squad {
	s := &Squad{
		deps: deps, id: id, cell: cell, members: map[string]*member{}, tokens: map[string]*joinToken{},
		emptySince: now, lastStep: now, encounterState: newEncounterState(), pending: map[string][]encounter.SquadEvent{},
	}
	s.threat.Store(int64(deps.Threat(cell)))
	s.seat(creator, name, state, now, now.Add(JoinTokenTTL))
	return s
}

// seat donne une place à userID, gardée jusqu'à reservedUntil s'il ne se connecte pas.
func (s *Squad) seat(userID, name string, state *profile.State, now, reservedUntil time.Time) {
	s.members[userID] = &member{userID: userID, displayName: name, initial: state, reservedUntil: reservedUntil, tokens: msgBurst, refilled: now, seat: s.freeSeat()}
	s.order = append(s.order, userID)
}

// Phase rend la phase courante.
func (s *Squad) Phase() matchpb.MatchPhase { return s.phase }

// Wave rend le rang du groupe en cours ou à venir, à partir de 1 (0 en LOBBY).
func (s *Squad) Wave() uint32 { return s.wave }

// Host rend l'hôte de géométrie, "" si aucun joueur n'est connecté.
func (s *Squad) Host() string { return s.host }

// Drain rend et vide les messages à envoyer.
func (s *Squad) Drain() []Outgoing {
	if s.rosterDirty {
		s.rosterDirty = false
		s.broadcast(matchpb.OpCode_OP_CODE_SQUAD_ROSTER, s.roster())
	}
	out := slices.Concat(s.out, s.waves)
	s.out, s.waves = nil, nil
	return out
}

// send envoie msg à to (nil : tous les joueurs connectés sauf except). Les événements du
// pas partent dans les ServerFrame (ADR 0010, point 5), les WaveState après eux.
func (s *Squad) send(op matchpb.OpCode, msg proto.Message, to []string, except string) {
	if frameEventOps[op] {
		s.events = append(s.events, frameEvent{msg: msg, to: to, except: except})
		return
	}
	data, err := proto.Marshal(msg)
	if err != nil {
		s.deps.Warn("match %s : message %v non sérialisable : %v", s.id, op, err)
		return
	}
	if op == matchpb.OpCode_OP_CODE_WAVE_STATE {
		s.waves = append(s.waves, Outgoing{Op: op, Data: data, To: to, Except: except})
		return
	}
	s.out = append(s.out, Outgoing{Op: op, Data: data, To: to, Except: except})
}

func (s *Squad) broadcast(op matchpb.OpCode, msg proto.Message) { s.send(op, msg, nil, "") }

func (s *Squad) fail(userID, code, detail string) {
	s.send(matchpb.OpCode_OP_CODE_MATCH_ERROR, &matchpb.MatchError{Code: code, Detail: detail}, []string{userID}, "")
}

// signal est l'entrée de Signal (runtime.MatchSignal), en JSON.
type signal struct {
	Op     string `json:"op"` // "token" : jeton d'un membre ; "join" : place réservée par un jeton
	UserID string `json:"user_id"`
	Token  string `json:"token"`
	// State : état qui fait foi du joueur, lu par rpc_join_squad hors de la boucle du match.
	State *profile.State `json:"state,omitempty"`
	// Name : pseudonyme du joueur, lu par rpc_join_squad avec son état (ADR 0015).
	Name string `json:"name,omitempty"`
}

// SignalReply est la réponse de Signal. Error porte un code de docs/rpc.md.
type SignalReply struct {
	Token     string `json:"token,omitempty"`
	ExpiresAt string `json:"expires_at,omitempty"`
	Error     string `json:"error,omitempty"`
}

// Signal sert rpc_create_squad (« token » : nouveau jeton pour un membre) et
// rpc_join_squad (« join » : réserve une place à qui présente un jeton valable).
func (s *Squad) Signal(data string, now time.Time) string {
	var in signal
	var reply SignalReply
	if err := json.Unmarshal([]byte(data), &in); err != nil || in.UserID == "" {
		reply.Error = "INVALID_ARGUMENT"
	} else {
		reply = s.signal(in, now)
	}
	out, _ := json.Marshal(reply)
	return string(out)
}

func (s *Squad) signal(in signal, now time.Time) SignalReply {
	switch in.Op {
	case "token":
		if !s.CanJoin(in.UserID) {
			return SignalReply{Error: "NOT_FOUND"}
		}
		var secret [32]byte
		for i := 0; i < len(secret); i += 8 {
			binary.BigEndian.PutUint64(secret[i:], s.deps.Random())
		}
		token := base64.RawURLEncoding.EncodeToString(secret[:])
		expires := now.Add(JoinTokenTTL)
		s.tokens[token] = &joinToken{expires: expires}
		return SignalReply{Token: token, ExpiresAt: expires.UTC().Format(time.RFC3339)}
	case "join":
		t := s.tokens[in.Token]
		switch {
		case t == nil || (t.usedBy != "" && t.usedBy != in.UserID):
			return SignalReply{Error: "NOT_FOUND"} // inconnu, ou consommé par un autre
		case t.usedBy != "" && s.CanJoin(in.UserID):
			return SignalReply{} // l'entrée même qui l'a consommé, rejouée
		case now.After(t.expires):
			return SignalReply{Error: "EXPIRED"}
		case s.CanJoin(in.UserID):
			return SignalReply{} // déjà membre : rejouer l'appel ne coûte rien
		case s.seats() >= s.deps.Config.Player.Squad.MaxPlayers:
			return SignalReply{Error: "SQUAD_FULL"}
		case in.State == nil || in.State.UserID != in.UserID:
			return SignalReply{Error: "INVALID_ARGUMENT"}
		}
		t.usedBy = in.UserID                     // usage unique : consommé par la première entrée réussie (ADR 0011)
		if m := s.members[in.UserID]; m != nil { // parti à terre : il reprend une place
			if s.userAt(m.seat) != "" {
				m.seat = s.freeSeat()
			}
			m.departed, m.leftAt = false, now
			return SignalReply{}
		}
		s.seat(in.UserID, in.Name, in.State, now, t.expires) // place libérée à l'échéance du jeton
		return SignalReply{}
	}
	return SignalReply{Error: "INVALID_ARGUMENT"}
}

// joinToken est un jeton d'entrée (ADR 0011) : 32 octets aléatoires en base64url sans
// remplissage (43 caractères), valable JoinTokenTTL, consommé par la première entrée
// réussie (usedBy).
type joinToken struct {
	expires time.Time
	usedBy  string
}

// CanJoin dit si userID peut ouvrir une connexion au match : il faut une place.
func (s *Squad) CanJoin(userID string) bool {
	m := s.members[userID]
	return m != nil && !m.departed
}

// seats compte les places occupées.
func (s *Squad) seats() int {
	n := 0
	for _, m := range s.members {
		if !m.departed {
			n++
		}
	}
	return n
}

// Connect note la connexion de userID ; à la première, son état est chargé. Les numéros
// de tir repartent de zéro à chaque connexion (ADR 0008, point 6).
func (s *Squad) Connect(userID string, now time.Time) {
	if !s.CanJoin(userID) {
		return
	}
	m := s.members[userID]
	if !m.everConnected {
		s.load(m)
	}
	m.connected, m.everConnected = true, true
	m.lastShotSeq, m.shot = 0, false
	m.resetFrames()
	s.emptySince = time.Time{}
	s.electHost(now)
	if s.host == userID {
		s.forgetHostPoses() // nouvelle connexion de l'hôte : ses variations repartent d'une pose absolue
	}
	// Sièges et hôte : d'abord au nouveau venu, puis aux autres (ADR 0010, point 2).
	roster := s.roster()
	s.send(matchpb.OpCode_OP_CODE_SQUAD_ROSTER, roster, []string{userID}, "")
	s.send(matchpb.OpCode_OP_CODE_SQUAD_ROSTER, roster, nil, userID)
	s.rosterDirty = false
	// Le nouveau venu reçoit l'état du match ; les autres, son score.
	s.send(matchpb.OpCode_OP_CODE_WAVE_STATE, s.waveState(now), []string{userID}, "")
	for _, id := range s.order {
		if other := s.members[id]; other.connected && other.life != nil {
			s.send(matchpb.OpCode_OP_CODE_SCORE_UPDATE, s.scoreOf(other), []string{userID}, "")
		}
	}
	s.send(matchpb.OpCode_OP_CODE_SCORE_UPDATE, s.scoreOf(m), nil, userID)
}

// load applique l'état qui fait foi du joueur, lu par le RPC : expérience, série, armes
// prêtées.
func (s *Squad) load(m *member) {
	cfg, state := s.deps.Config, m.initial
	m.life, m.xp, m.streak = newLife(cfg.Player), state.XP, state.Streak
	m.arsenal = newArsenal(cfg.Weapons, s.deps.Table.UnlockedWeapons(s.level(m)))
	for _, weapon := range state.LoanedWeapons {
		m.arsenal.loan(weapon, cfg.Pickups.WeaponCrate.LoanAmmo[weapon])
	}
	m.shownHealth = m.life.points()
}

func (s *Squad) level(m *member) int { return s.deps.Table.Level(m.xp) }

// Disconnect note la déconnexion de userID : sa place est gardée seatHold.
func (s *Squad) Disconnect(userID string, now time.Time) {
	m := s.members[userID]
	if m == nil || !m.connected {
		return
	}
	m.connected, m.leftAt, s.rosterDirty = false, now, true
	s.dropShotsAt(userID)
	if s.connected() == 0 {
		s.emptySince = now
	}
	s.electHost(now)
}

func (s *Squad) connected() int {
	n := 0
	for _, m := range s.members {
		if m.connected {
			n++
		}
	}
	return n
}

// electHost garde l'hôte s'il est connecté, sinon désigne le membre connecté le plus
// ancien selon candidate et envoie HostMigration avec le dernier RobotSnapshot.
func (s *Squad) electHost(now time.Time) {
	if m := s.members[s.host]; m != nil && m.connected {
		return
	}
	s.host = ""
	if id := s.candidate(s.order); id != "" {
		s.setHost(id, now)
	}
}

// passHost passe l'hôte au membre suivant selon candidate, dans l'ordre des places à
// partir de l'hôte, comme pour une perte d'hôte (ADR 0008, point 4). Sans autre membre
// connecté, l'hôte reste.
func (s *Squad) passHost(now time.Time) {
	i := slices.Index(s.order, s.host)
	if id := s.candidate(slices.Concat(s.order[i+1:], s.order[:max(i, 0)])); id != "" {
		s.setHost(id, now)
	}
}

// candidate rend, parmi ids pris dans l'ordre, le premier membre connecté dont le dernier
// PlayerState n'est pas PAUSED : un joueur en pause, ou pas encore aligné sur le repère
// d'escouade, ne peut pas simuler les robots. S'il n'y en a aucun, le premier membre
// connecté ; "" sans membre connecté (ADR 0008, point 4, amendement de l'issue #20).
func (s *Squad) candidate(ids []string) string {
	first := ""
	for _, id := range ids {
		switch m := s.members[id]; {
		case !m.connected:
		case !m.life.paused:
			return id
		case first == "":
			first = id
		}
	}
	return first
}

// setHost désigne l'hôte ; un changement d'hôte est annoncé par HostMigration, avec les
// dernières poses des robots, et suivi de trames complètes. Le délai de silence de l'hôte
// en ENCOUNTER (hostRobotsTimeout) repart de now.
func (s *Squad) setHost(id string, now time.Time) {
	s.host, s.hostHeard = id, now
	s.forgetHostPoses()
	if s.hosted {
		s.broadcast(matchpb.OpCode_OP_CODE_HOST_MIGRATION, &matchpb.HostMigration{
			NewHostSeat: s.seatOf(s.host), LastSnapshot: s.lastSnapshot(),
		})
		s.rosterDirty = true
		for _, m := range s.members {
			m.needFull = true
		}
	}
	s.hosted = true
}

// allow décompte un message de m ; faux au-delà de la limite de débit.
func (m *member) allow(now time.Time) bool {
	m.tokens = min(msgBurst, m.tokens+now.Sub(m.refilled).Seconds()*msgRatePerS)
	m.refilled = now
	if m.tokens < 1 {
		return false
	}
	m.tokens--
	return true
}

// Step avance le match à now : minuteries des joueurs, phases, places et fermeture. Faux
// quand le match doit se fermer ; le groupe en cours est alors réglé tel qu'il est.
func (s *Squad) Step(now time.Time) bool {
	dt := max(0, now.Sub(s.lastStep).Seconds())
	s.lastStep = now
	s.stepPlayers(dt, now)
	s.stepPhase(now)
	for _, id := range slices.Clone(s.order) {
		m := s.members[id]
		gone := m.everConnected && !m.connected && now.Sub(m.leftAt) >= seatHold
		unclaimed := !m.everConnected && !now.Before(m.reservedUntil)
		if m.departed || (!gone && !unclaimed) {
			continue
		}
		if m.life != nil && m.life.status == matchpb.PlayerStatus_DOWNED {
			m.departed, s.rosterDirty = true, true // place libérée, mise à terre en cours (ADR 0008, point 7)
		} else {
			s.remove(id)
		}
	}
	// Un jeton échu reste connu une heure : rpc_join_squad répond EXPIRED, pas NOT_FOUND.
	for token, t := range s.tokens {
		if now.Sub(t.expires) > expiredTokenMemory {
			delete(s.tokens, token)
		}
	}
	s.stepFrames(now)
	if !s.emptySince.IsZero() && now.Sub(s.emptySince) >= emptyClose {
		s.Close(now)
		return false
	}
	return true
}

// remove retire un joueur de l'escouade.
func (s *Squad) remove(id string) {
	s.deps.Left(s.id, id)
	delete(s.members, id)
	s.rosterDirty = true
	s.order = slices.DeleteFunc(s.order, func(other string) bool { return other == id })
}

func (s *Squad) scoreOf(m *member) *matchpb.ScoreUpdate {
	return &matchpb.ScoreUpdate{
		Seat: m.seat, StreakScore: m.streak.Score, Multiplier: float32(s.deps.Rules.Multiplier(m.streak.Kills)), Health: m.life.points(),
	}
}

func (s *Squad) sendScore(m *member, now time.Time) {
	m.shownHealth, m.lastScore = m.life.points(), now
	s.broadcast(matchpb.OpCode_OP_CODE_SCORE_UPDATE, s.scoreOf(m))
}

// roster rend les sièges occupés, de la place la plus ancienne à la plus récente, et le
// siège de l'hôte (0 sans hôte).
func (s *Squad) roster() *matchpb.SquadRoster {
	roster := &matchpb.SquadRoster{HostSeat: s.seatOf(s.host)}
	for _, id := range s.order {
		if m := s.members[id]; !m.departed {
			roster.Seats = append(roster.Seats, &matchpb.SeatAssignment{Seat: m.seat, UserId: id, Connected: m.connected, DisplayName: m.displayName})
		}
	}
	return roster
}
