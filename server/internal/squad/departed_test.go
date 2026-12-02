package squad

import (
	"slices"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
)

// ADR 0008, point 7 : un joueur à terre qui se déconnecte reste à terre. Sa place est
// libérée au bout de 30 s, mais il meurt au bout de 45 s : sa série se termine et le
// règlement du groupe l'enregistre. Il quitte ensuite l'escouade.
func TestDownedPlayerWhoLeavesStillDies(t *testing.T) {
	h := combat(t)
	h.s.members["p2"].streak.Kills, h.s.members["p2"].streak.Score, h.s.members["p2"].streak.Groups = 5, 500, 2
	h.s.members["p2"].life.damage(100)
	h.s.Disconnect("p2", h.now)
	h.advance(31 * time.Second)
	if h.s.CanJoin("p2") || h.s.seats() != 2 || h.s.members["p2"] == nil {
		t.Fatalf("après 31 s : place gardée %v, %d places", h.s.CanJoin("p2"), h.s.seats())
	}
	if reply := h.signal("token", "p2", ""); reply.Error != "NOT_FOUND" {
		t.Errorf("jeton d'un joueur sans place : %+v", reply)
	}
	h.drain()
	h.advance(15 * time.Second)
	died := false
	for _, state := range downedStates(h, h.drain()) {
		died = died || (state.UserId == "p2" && state.RemainingMs == 0 && state.ReviveProgress == 0)
	}
	if !died || h.s.members["p2"] != nil || !slices.Equal(h.s.log.events["p2"], []encounter.SquadEvent{{Kind: encounter.SquadDied}}) {
		t.Fatalf("mort annoncée %v, membre %v, événements %v", died, h.s.members["p2"], h.s.log.events["p2"])
	}
	h.stand("host", 0, 0)
	h.killAll("host")
	h.advance(100 * time.Millisecond)
	var p2 *encounter.SquadPlayer
	for i, player := range h.settled[0].Players {
		if player.UserID == "p2" {
			p2 = &h.settled[0].Players[i]
		}
	}
	if len(h.settled) != 1 || p2 == nil || !slices.Equal(p2.Events, []encounter.SquadEvent{{Kind: encounter.SquadDied}}) {
		t.Errorf("règlement : %+v", h.settled)
	}
}

// Un joueur à terre et parti peut encore être relevé ; il reprend une place s'il en
// réserve une avant la fin de sa mise à terre.
func TestDownedPlayerWhoLeavesCanBeRevivedAndRejoin(t *testing.T) {
	h := combat(t)
	h.s.members["p3"].life.damage(100)
	h.s.Disconnect("p3", h.now)
	h.advance(31 * time.Second)
	h.signal("join", "p3", h.signal("token", "host", "").Token)
	if !h.s.CanJoin("p3") || h.s.members["p3"].life.status != matchpb.PlayerStatus_DOWNED {
		t.Fatal("le joueur à terre reprend sa place, toujours à terre")
	}
	h.s.members["p3"].departed = true
	h.stand("p2", 0, 2)
	h.advance(3100 * time.Millisecond)
	if h.s.members["p3"] != nil || len(h.s.log.events["p3"]) != 0 {
		t.Errorf("relevé sans place : %v, événements %v", h.s.members["p3"], h.s.log.events["p3"])
	}
}

// Une mort pendant l'entracte est réglée avec le groupe suivant, ou seule à la fermeture
// du match, sous le rang du groupe qui aurait suivi.
func TestDeathOutsideAWaveIsSettled(t *testing.T) {
	h := combat(t)
	h.s.members["p3"].life.damage(100)
	h.stand("host", 0, 0)
	h.killAll("host")
	h.advance(46 * time.Second)
	if len(h.settled) != 1 || h.s.Phase() == matchpb.MatchPhase_ENCOUNTER || !slices.Equal(h.s.pending["p3"], []encounter.SquadEvent{{Kind: encounter.SquadDied}}) {
		t.Fatalf("mort pendant l'entracte : %v, en attente %v", h, h.s.pending)
	}
	h.s.Close(h.now)
	if len(h.settled) != 2 || h.settled[1].Wave != 2 || h.settled[1].Destroyed || len(h.settled[1].Players) != 1 || h.settled[1].Players[0].UserID != "p3" {
		t.Fatalf("règlement à la fermeture : %+v", h.settled[1:])
	}
	h = combat(t)
	h.s.members["p3"].life.damage(100)
	h.advance(time.Second) // 3 m à pied (vitesse plafonnée)
	h.stand("p2", 0, 0)
	h.killAll("p2")
	h.advance(41 * time.Second) // mort à 45 s, entracte de 40 s au plus
	if h.s.Phase() != matchpb.MatchPhase_SCANNING || len(h.s.pending["p3"]) != 1 {
		t.Fatalf("avant le groupe suivant : %v, en attente %v", h, h.s.pending)
	}
	h.send("host", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 30})
	if h.s.Phase() != matchpb.MatchPhase_ENCOUNTER || !slices.Equal(h.s.log.events["p3"], []encounter.SquadEvent{{Kind: encounter.SquadDied}}) || len(h.s.pending) != 0 {
		t.Errorf("mort reportée sur le groupe suivant : %v", h.s.log.events)
	}
}

// ADR 0008, point 6 : shot_seq repart à chaque connexion, y compris dans les 30 s.
func TestShotSeqRestartsOnEachConnection(t *testing.T) {
	h := combat(t)
	soldier := h.robotOf("SOLDIER")
	h.advance(time.Second) // 3 m à pied (vitesse plafonnée)
	h.stand("p2", 0, 0)
	h.shoot("p2", soldier)
	h.s.Disconnect("p2", h.now)
	h.advance(10 * time.Second)
	h.s.Connect("p2", h.now)
	h.stand("p2", 0, 0)
	h.drain()
	h.seq["p2"] = 0
	h.shoot("p2", soldier)
	if codes := errorsTo(h, "p2", h.drain()); len(codes) != 0 || h.s.robots[soldier].health != 20 {
		t.Errorf("tir n° 1 après reconnexion : %v", codes)
	}
	h.seq["p2"] = 0
	h.advance(time.Second)
	h.shoot("p2", soldier)
	if codes := errorsTo(h, "p2", h.drain()); !slices.Equal(codes, []string{ErrDuplicateShot}) {
		t.Errorf("numéro déjà vu sur la même connexion : %v", codes)
	}
}
