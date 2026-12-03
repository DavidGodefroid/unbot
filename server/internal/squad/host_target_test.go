package squad

import (
	"slices"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

func fireIntents(h *harness, userID string, out []Outgoing) []*matchpb.RobotFireIntent {
	return find(h, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, userID, out, func() *matchpb.RobotFireIntent { return &matchpb.RobotFireIntent{} })
}

// framedFireIntents rend les tirs relayés à userID dans ses ServerFrame seulement : le
// client ne les lit que là (ADR 0010, point 5).
func framedFireIntents(h *harness, userID string, out []Outgoing) []*matchpb.RobotFireIntent {
	var framed []Outgoing
	for _, o := range out {
		if o.Op == matchpb.OpCode_OP_CODE_SERVER_FRAME {
			framed = append(framed, o)
		}
	}
	return fireIntents(h, userID, framed)
}

// Issue #23, amendement de l'ADR 0008 : un RobotFireIntent accepté est relayé à tous les
// joueurs connectés sauf l'hôte, et à l'hôte aussi quand il est la cible ; il y répond
// comme un coéquipier. Un tir refusé n'est relayé à personne.
func TestHostTargetGetsItsRobotsShots(t *testing.T) {
	h := combat(t)
	soldier, scout := h.robotOf("SOLDIER"), h.robotOf("SCOUT")
	h.advance(3 * time.Second)
	h.drain()

	// L'hôte fait tirer un robot sur lui-même : il reçoit le relais, avec son siège.
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: soldier, TargetSeat: 1, Muzzle: vec(0, 1.3, 5), ShotSeq: 1})
	h.advance(100 * time.Millisecond)
	out := h.drain()
	for _, user := range []string{"host", "p2", "p3"} {
		got := framedFireIntents(h, user, out)
		if len(got) != 1 || got[0].RobotId != soldier || got[0].ShotSeq != 1 || got[0].TargetSeat != 1 || got[0].TargetUserId != "" {
			t.Errorf("%s : relais du tir sur l'hôte %v, erreurs de l'hôte %v", user, got, errorsTo(h, "host", out))
		}
	}
	h.send("host", matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: soldier, ShotSeq: 1})
	if out := h.drain(); len(errorsTo(h, "host", out)) != 0 || h.s.members["host"].life.points() != 94 {
		t.Errorf("DamageReport de l'hôte : erreurs %v, vie %d, attendu 94", errorsTo(h, "host", out), h.s.members["host"].life.points())
	}

	// L'hôte fait tirer sur un coéquipier : seuls les autres reçoivent le relais.
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: scout, TargetSeat: 2, Muzzle: vec(0, 1.3, 5), ShotSeq: 1})
	h.advance(100 * time.Millisecond)
	out = h.drain()
	if got := fireIntents(h, "host", out); len(got) != 0 {
		t.Errorf("l'hôte non ciblé reçoit le relais : %v", got)
	}
	for _, user := range []string{"p2", "p3"} {
		if got := fireIntents(h, user, out); len(got) != 1 || got[0].RobotId != scout || got[0].TargetSeat != 2 {
			t.Errorf("%s : relais du tir sur p2 %v", user, got)
		}
	}

	// Tir refusé pour la cadence, même sur l'hôte : aucun relais, MatchError à l'hôte seul.
	h.send("host", matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: scout, TargetSeat: 1, Muzzle: vec(0, 1.3, 5), ShotSeq: 2})
	h.advance(100 * time.Millisecond)
	out = h.drain()
	for _, user := range []string{"host", "p2", "p3"} {
		if got := fireIntents(h, user, out); len(got) != 0 {
			t.Errorf("%s : relais d'un tir refusé %v", user, got)
		}
	}
	if got := errorsTo(h, "host", out); !slices.Equal(got, []string{ErrFireRate}) {
		t.Errorf("erreurs de l'hôte : %v", got)
	}
	if a, b := errorsTo(h, "p2", out), errorsTo(h, "p3", out); len(a)+len(b) != 0 {
		t.Errorf("erreurs envoyées aux coéquipiers : %v %v", a, b)
	}
	h.send("host", matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: scout, ShotSeq: 2})
	if got := errorsTo(h, "host", h.drain()); !slices.Equal(got, []string{ErrUnknownShot}) || h.s.members["host"].life.points() != 94 {
		t.Errorf("réponse à un tir refusé : %v, vie %d", got, h.s.members["host"].life.points())
	}
}
