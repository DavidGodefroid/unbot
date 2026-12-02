package squad

import (
	"slices"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// ADR 0008, point 11 : un saut au-delà de la vitesse plafonnée n'est pas retenu pour les
// contrôles de distance (tir, ramassage, relève) ; la dernière position plausible reste.
func TestDeclaredSpeedIsCapped(t *testing.T) {
	h := combat(t)
	soldier := h.robotOf("SOLDIER")
	h.advance(100 * time.Millisecond)
	h.stand("p2", 3, 80) // 80 m en 100 ms
	if p := h.s.members["p2"].pos; p.X != 3 || p.Z != 0 {
		t.Fatalf("saut retenu : %v", p)
	}
	h.seq["p2"]++
	h.send("p2", matchpb.OpCode_OP_CODE_SHOT_CLAIM, &matchpb.ShotClaim{ShotSeq: h.seq["p2"], Origin: vec(3, 1.5, 80), Direction: vec(0, 0, -1), RobotId: soldier, Distance: 75})
	if codes := errorsTo(h, "p2", h.drain()); !slices.Equal(codes, []string{ErrImplausible}) {
		t.Errorf("tir après le saut : %v", codes)
	}
	h.stand("p2", 3, 1.5) // 1,5 m : dans la tolérance de suivi
	h.advance(time.Second)
	h.stand("p2", 3, 9) // 7,5 m en 1 s : sous 7 m/s plus la tolérance
	if p := h.s.members["p2"].pos; p.Z != 9 {
		t.Errorf("marche retenue : %v", p)
	}
	// Relève depuis 50 m : le saut à côté du joueur à terre n'est pas retenu.
	h.s.members["p3"].life.damage(100)
	h.advance(100 * time.Millisecond)
	h.stand("p2", 0, 3.5)
	h.advance(4 * time.Second)
	if h.s.members["p3"].life.status != matchpb.PlayerStatus_DOWNED {
		t.Error("relevé depuis une position invraisemblable")
	}
}

// ADR 0008, point 11 : cadence et temps de visée de robots.json pour RobotFireIntent.
func TestRobotFireCadence(t *testing.T) {
	h := combat(t)
	fire := func(robot, seq uint32) []string {
		h.send("host", matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: robot, TargetUserId: "p3", ShotSeq: seq, Muzzle: vec(0, 1, 5)})
		return errorsTo(h, "host", h.drain())
	}
	soldier, scout := h.robotOf("SOLDIER"), h.robotOf("SCOUT")
	// Placés il y a 1 s (startWave) : visée de 1,0 s (soldat) faite, 1,2 s (éclaireur) aussi
	// à la tolérance de 0,3 s près.
	var codes []string
	for seq := uint32(1); seq <= 10; seq++ {
		codes = append(codes, fire(soldier, seq)...)
	}
	if len(codes) != 7 || codes[0] != ErrFireRate {
		t.Errorf("dix tirs simultanés d'un soldat (rafale de 3) : %v", codes)
	}
	if got := fire(scout, 1); len(got) != 0 || !slices.Equal(fire(scout, 2), []string{ErrFireRate}) {
		t.Errorf("éclaireur : %v", got)
	}
	h.advance(3500 * time.Millisecond) // pause de 2,5 s et visée de 1,2 s, moins 0,3 s : 3,4 s
	if got := fire(scout, 3); len(got) != 0 {
		t.Errorf("éclaireur après sa pause et sa visée : %v", got)
	}
	// Soldat : 3,0 s de pause et 1,0 s de visée, moins 0,3 s : 3,7 s.
	if got := fire(soldier, 11); !slices.Equal(got, []string{ErrFireRate}) {
		t.Errorf("soldat avant la fin de sa pause : %v", got)
	}
	h.advance(300 * time.Millisecond)
	if got := fire(soldier, 12); len(got) != 0 {
		t.Errorf("soldat après sa pause : %v", got)
	}
}
