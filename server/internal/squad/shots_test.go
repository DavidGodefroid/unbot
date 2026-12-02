package squad

import (
	"slices"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
)

// combat rend une escouade de trois en plein groupe, joueurs debout près de l'origine.
func combat(t *testing.T) *harness {
	t.Helper()
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.join("p2", "p3")
	h.advance(time.Second)
	h.startWave("host")
	h.stand("host", 0, 0)
	h.stand("p2", 3, 0)
	h.stand("p3", 0, 3)
	h.drain()
	return h
}

func (h *harness) robotOf(kind string) uint32 {
	for _, id := range sortedKeys(h.s.robots) {
		if h.s.robots[id].kind == kind {
			return id
		}
	}
	h.t.Fatalf("aucun %s dans le groupe", kind)
	return 0
}

func TestShotClaimChecks(t *testing.T) {
	h := combat(t)
	scout := h.robotOf("SCOUT")
	claim := func(change func(c *matchpb.ShotClaim)) []string {
		h.advance(time.Second)
		h.seq["host"]++
		c := &matchpb.ShotClaim{ShotSeq: h.seq["host"], Weapon: matchpb.WeaponId_PISTOL, Origin: vec(0, 1.5, 0),
			Direction: vec(0, 0, 1), RobotId: scout, Distance: 5}
		change(c)
		h.send("host", matchpb.OpCode_OP_CODE_SHOT_CLAIM, c)
		return errorsTo(h, "host", h.drain())
	}
	cases := []struct {
		name   string
		change func(c *matchpb.ShotClaim)
		want   string
	}{
		{"arme verrouillée au niveau 1", func(c *matchpb.ShotClaim) { c.Weapon = matchpb.WeaponId_SNIPER_RIFLE }, ErrWeaponLocked},
		{"robot inconnu", func(c *matchpb.ShotClaim) { c.RobotId = 99 }, ErrUnknownRobot},
		{"distance déclarée fausse", func(c *matchpb.ShotClaim) { c.Distance = 40 }, ErrImplausible},
		{"tireur ailleurs", func(c *matchpb.ShotClaim) { c.Origin = vec(10, 1.5, 0); c.Distance = 11 }, ErrImplausible},
		{"au-delà de la portée maximale", func(c *matchpb.ShotClaim) { c.Distance = 500 }, ErrImplausible},
		{"direction opposée au robot", func(c *matchpb.ShotClaim) { c.Direction = vec(0, 0, -1) }, ErrImplausible},
		{"direction nulle", func(c *matchpb.ShotClaim) { c.Direction = vec(0, 0, 0) }, ErrImplausible},
		{"tir admis", func(*matchpb.ShotClaim) {}, ""},
		{"numéro de tir rejoué", func(c *matchpb.ShotClaim) { c.ShotSeq = 1 }, ErrDuplicateShot},
	}
	for _, tc := range cases {
		if got := claim(tc.change); !slices.Equal(got, []string{tc.want}) && (tc.want != "" || len(got) != 0) {
			t.Errorf("%s : %v, attendu %s", tc.name, got, tc.want)
		}
	}
	// Un tir refusé n'a aucun effet : ni balle, ni numéro de tir (ADR 0008, point 1).
	if g := h.s.members["host"].arsenal.guns["PISTOL"]; g.magazine != 11 || h.s.members["host"].lastShotSeq != 8 {
		t.Errorf("après un seul tir admis : chargeur %d, dernier numéro %d", g.magazine, h.s.members["host"].lastShotSeq)
	}
	// Cadence : trois tirs reçus au même instant, seul le premier passe.
	h.advance(time.Second)
	soldier := h.robotOf("SOLDIER")
	h.shoot("host", soldier)
	h.shoot("host", soldier)
	h.shoot("host", soldier)
	if got := errorsTo(h, "host", h.drain()); !slices.Equal(got, []string{ErrFireRate, ErrFireRate}) {
		t.Errorf("cadence : %v", got)
	}
	// Un joueur à terre ne tire pas.
	h.s.members["p2"].life.damage(100)
	h.shoot("p2", scout)
	if got := errorsTo(h, "p2", h.drain()); !slices.Equal(got, []string{ErrNotAlive}) {
		t.Errorf("à terre : %v", got)
	}
}

func TestArrivalInvulnerability(t *testing.T) {
	h := newHarness(t)
	h.s.Connect("host", h.now)
	h.join("p2")
	h.advance(time.Second)
	h.send("host", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 10})
	scout := h.robotOf("SCOUT")
	h.send("host", matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{Robots: []*matchpb.RobotPlacement{{RobotId: scout, Position: vec(0, 0, 5)}}})
	h.stand("host", 0, 0)
	h.shoot("host", scout)
	if h.s.robots[scout].health != 40 {
		t.Fatalf("touché pendant l'arrivée : vie %d", h.s.robots[scout].health)
	}
	h.advance(500 * time.Millisecond)
	h.shoot("host", scout)
	if !h.s.robots[scout].destroyed {
		t.Fatal("point faible au pistolet après l'arrivée : 40 dégâts, l'Éclaireur doit être détruit")
	}
}

// Points au tireur, 30 % aux autres en jeu (mêmes valeurs que Game.Core), rien à terre.
func TestKillPointsAndAssists(t *testing.T) {
	h := combat(t)
	h.s.members["p3"].life.damage(100)
	h.drain()
	soldier := h.robotOf("SOLDIER")
	for i := 0; i < 3; i++ {
		h.shoot("host", soldier)
		h.advance(400 * time.Millisecond)
	}
	out := h.drain()
	kills := find(h, matchpb.OpCode_OP_CODE_KILL_CONFIRMED, "p2", out, func() *matchpb.KillConfirmed { return &matchpb.KillConfirmed{} })
	if len(kills) != 1 || kills[0].Points != 25 || !slices.Equal(kills[0].AssistSeats, []uint32{2}) {
		t.Fatalf("kill : %v", kills)
	}
	damaged := find(h, matchpb.OpCode_OP_CODE_ROBOT_DAMAGED, "p3", out, func() *matchpb.RobotDamaged { return &matchpb.RobotDamaged{} })
	if len(damaged) != 3 || damaged[0].Health != 60 || damaged[2].Health != 0 {
		t.Errorf("dégâts : %v", damaged)
	}
	if p2 := h.s.members["p2"]; p2.streak.Score != 8 || p2.streak.Kills != 0 || p2.xp != 8 || h.s.members["p3"].streak.Score != 0 {
		t.Errorf("assistance : p2 %+v, p3 %+v", p2.streak, h.s.members["p3"].streak)
	}
	scores := find(h, matchpb.OpCode_OP_CODE_SCORE_UPDATE, "p3", out, func() *matchpb.ScoreUpdate { return &matchpb.ScoreUpdate{} })
	last := map[string]*matchpb.ScoreUpdate{}
	for _, update := range scores {
		last[h.s.userAt(update.Seat)] = update
	}
	if last["host"].GetStreakScore() != 25 || last["host"].GetMultiplier() != 1.1 || last["p2"].GetStreakScore() != 8 {
		t.Errorf("ScoreUpdate : %v", last)
	}
	if events := h.s.log.events; len(events["host"]) != 1 || events["p2"][0] != (encounter.SquadEvent{Kind: encounter.SquadAssist, ShooterPoints: 25}) || len(events["p3"]) != 0 {
		t.Errorf("événements à régler : %+v", events)
	}
}
