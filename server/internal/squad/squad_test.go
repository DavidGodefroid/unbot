package squad

import (
	"encoding/base64"
	"strings"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
)

func waveStates(h *harness, out []Outgoing) []*matchpb.WaveState {
	return find(h, matchpb.OpCode_OP_CODE_WAVE_STATE, "", out, func() *matchpb.WaveState { return &matchpb.WaveState{} })
}

// Annexe D : LOBBY, SCANNING sur deux joueurs, ENCOUNTER sur la surface de l'hôte,
// INTERMISSION de 20 à 40 s après le dernier robot, puis retour au scan.
func TestLifecycle(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.advance(time.Second)
	if h.s.Phase() != matchpb.MatchPhase_LOBBY || h.s.Host() != "host" {
		t.Fatalf("seul : %v, hôte %q", h, h.s.Host())
	}
	h.join("p2")
	h.drain()
	h.advance(100 * time.Millisecond)
	if states := waveStates(h, h.drain()); h.s.Phase() != matchpb.MatchPhase_SCANNING || len(states) != 1 || states[0].Wave != 1 {
		t.Fatalf("deux joueurs : %v, %v", h, states)
	}
	h.send("p2", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 30})
	if codes := errorsTo(h, "p2", h.drain()); len(codes) != 1 || codes[0] != ErrNotHost || h.s.Phase() != matchpb.MatchPhase_SCANNING {
		t.Fatalf("surface envoyée par un autre que l'hôte : %v", codes)
	}
	h.startWave()
	states := waveStates(h, h.drain())
	if len(states) == 0 || states[0].Phase != matchpb.MatchPhase_ENCOUNTER || len(states[0].Spawns) < 4 || states[0].Seed == 0 {
		t.Fatalf("composition (palier 20 à 100 m², deux joueurs) : %v", states)
	}
	h.stand("host", 0, 0)
	h.killAll("host")
	h.advance(100 * time.Millisecond)
	states = waveStates(h, h.drain())
	if h.s.Phase() != matchpb.MatchPhase_INTERMISSION || len(states) == 0 {
		t.Fatalf("après le dernier robot : %v", h)
	}
	next := states[len(states)-1].NextWaveInMs
	if next < 19000 || next > 40000 || len(h.settled) != 1 || !h.settled[0].Destroyed || h.settled[0].Wave != 1 {
		t.Fatalf("entracte de %d ms, règlements %+v", next, h.settled)
	}
	kills := 0
	for _, player := range h.settled[0].Players {
		for _, event := range player.Events {
			if event.Kind == encounter.SquadKill {
				kills++
			}
		}
	}
	if kills != len(h.settled[0].Composition.Robots) || len(h.settled[0].Players) != 2 {
		t.Errorf("règlement : %d kills pour %d robots, %d joueurs", kills, len(h.settled[0].Composition.Robots), len(h.settled[0].Players))
	}
	h.advance(time.Duration(next)*time.Millisecond + time.Second)
	if h.s.Phase() != matchpb.MatchPhase_SCANNING || h.s.Wave() != 2 {
		t.Fatalf("fin de l'entracte : %v", h)
	}
}

func TestJoinTokens(t *testing.T) {
	h := newHarness(t)
	token := h.signal("token", "host", "").Token
	// ADR 0011 : base64url sans remplissage, 43 caractères, 256 bits ; un nouveau à chaque appel.
	if raw, err := base64.RawURLEncoding.DecodeString(token); err != nil || len(token) != 43 || len(raw) != 32 || h.signal("token", "host", "").Token == token {
		t.Fatalf("jeton %q", token)
	}
	if got := h.signal("token", "stranger", "").Error; got != "NOT_FOUND" {
		t.Errorf("jeton demandé par un non-membre : %q", got)
	}
	if got := h.signal("join", "p2", strings.Repeat("A", 43)).Error; got != "NOT_FOUND" {
		t.Errorf("jeton inconnu : %q", got)
	}
	// Usage unique : la première entrée réussie le consomme ; la rejouer ne coûte rien.
	for _, user := range []string{"p2", "p2", "p3"} {
		if got := h.signal("join", user, token).Error; (got == "") != (user == "p2") || (user == "p3" && got != "NOT_FOUND") {
			t.Fatalf("%s : %q", user, got)
		}
	}
	h.join("p3", "p4")
	expiring := h.signal("token", "host", "").Token
	if got := h.signal("join", "p5", expiring).Error; got != "SQUAD_FULL" || h.s.CanJoin("p5") || !h.s.CanJoin("p4") {
		t.Errorf("cinquième joueur : %q", got)
	}
	if got := h.signal("join", "p4", expiring).Error; got != "" || h.s.tokens[expiring].usedBy != "" {
		t.Errorf("un membre ne consomme pas le jeton : %q", got)
	}
	h.s.Connect("host", h.now)
	h.s.Disconnect("p3", h.now)
	h.s.Disconnect("p4", h.now)
	h.advance(JoinTokenTTL + time.Second) // les pas du match ne font pas oublier le jeton
	if got := h.signal("join", "p5", expiring).Error; got != "EXPIRED" {
		t.Errorf("jeton de plus de 2 minutes : %q", got)
	}
	// Les places réservées sans connexion sont libérées après la durée du jeton.
	if h.s.CanJoin("p2") || len(h.s.members) != 1 || !h.s.CanJoin("host") {
		t.Errorf("places jamais occupées : %d", len(h.s.members))
	}
	if got := h.signal("bogus", "host", "").Error; got != "INVALID_ARGUMENT" || h.s.Signal("{", h.now) != `{"error":"INVALID_ARGUMENT"}` {
		t.Errorf("signal inconnu : %q", got)
	}
}

// Place gardée 30 s ; l'hôte perdu est remplacé par le membre connecté le plus ancien,
// avec le dernier RobotSnapshot ; le match se ferme après 60 s sans joueur.
func TestSeatsHostMigrationAndClose(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.join("p2", "p3")
	h.advance(time.Second)
	h.startWave()
	snapshot := &matchpb.RobotSnapshot{Tick: 7, Robots: []*matchpb.RobotPose{{RobotId: 1, Position: vec(1, 0, 4)}}}
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, snapshot)
	h.send("p2", matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, snapshot)
	if codes := errorsTo(h, "p2", h.drain()); len(codes) != 1 || codes[0] != ErrNotHost {
		t.Fatalf("instantané d'un autre que l'hôte : %v", codes)
	}
	h.s.Disconnect("host", h.now)
	migrations := find(h, matchpb.OpCode_OP_CODE_HOST_MIGRATION, "p3", h.drain(), func() *matchpb.HostMigration { return &matchpb.HostMigration{} })
	if h.s.Host() != "p2" || len(migrations) != 1 || h.s.userAt(migrations[0].NewHostSeat) != "p2" || migrations[0].LastSnapshot.GetTick() != 7 {
		t.Fatalf("migration : hôte %q, %v", h.s.Host(), migrations)
	}
	h.advance(15 * time.Second)
	h.send("p2", matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, snapshot) // nouvel hôte actif : pas de migration en combat
	h.advance(14 * time.Second)
	if !h.s.CanJoin("host") {
		t.Fatal("place perdue avant 30 s")
	}
	h.s.Connect("host", h.now)
	if h.s.Host() != "p2" {
		t.Error("l'ancien hôte qui revient ne reprend pas la main")
	}
	h.s.Disconnect("p3", h.now)
	h.advance(31 * time.Second)
	if h.s.CanJoin("p3") {
		t.Error("place gardée plus de 30 s")
	}
	h.s.Disconnect("p2", h.now)
	h.s.Disconnect("host", h.now)
	if h.s.Host() != "" || !h.advance(59*time.Second) {
		t.Fatal("fermé avant 60 s sans joueur")
	}
	if h.advance(2*time.Second) || len(h.settled) != 1 || h.settled[0].Destroyed {
		t.Fatalf("fermeture : règlements %+v", h.settled)
	}
}
