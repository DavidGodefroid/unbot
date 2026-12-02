//go:build integration

package itest

import (
	"fmt"
	"math"
	"strings"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// Scénarios de la relecture du match d'escouade (issue #20), joués contre Nakama et
// corrigés selon l'ADR 0008.

// seedState pose l'état d'un joueur en base avant ses RPC d'escouade.
func seedState(t *testing.T, userID string, xp, kills, score, groups int64) {
	t.Helper()
	sqlExec(t, fmt.Sprintf(`INSERT INTO player_state (user_id, xp, streak_kills, streak_score, streak_groups, best_streak)
		VALUES ('%[1]s', %[2]d, %[3]d, %[4]d, %[5]d, %[4]d)
		ON CONFLICT (user_id) DO UPDATE SET xp = %[2]d, streak_kills = %[3]d, streak_score = %[4]d, streak_groups = %[5]d, best_streak = %[4]d`,
		userID, xp, kills, score, groups))
}

func (p *squadPlayer) id() string { return p.session.UserID }

func length(v *matchpb.Vec3) float64 {
	return math.Sqrt(float64(v.X)*float64(v.X) + float64(v.Y)*float64(v.Y) + float64(v.Z)*float64(v.Z))
}

func sub(a, b *matchpb.Vec3) *matchpb.Vec3 {
	return &matchpb.Vec3{X: a.X - b.X, Y: a.Y - b.Y, Z: a.Z - b.Z}
}

// toward rend la direction unitaire de from vers to.
func toward(from, to *matchpb.Vec3) *matchpb.Vec3 {
	d := sub(to, from)
	n := float32(length(d))
	return &matchpb.Vec3{X: d.X / n, Y: d.Y / n, Z: d.Z / n}
}

// shootAt déclare un tir de p sur le robot posé en at, dans la direction donnée, sans point
// faible, distance calculée depuis la position de p.
func (p *squadPlayer) shootAt(t *testing.T, matchID string, robotID uint32, weapon matchpb.WeaponId, at, direction *matchpb.Vec3) {
	t.Helper()
	p.seq++
	p.send(t, matchID, matchpb.OpCode_OP_CODE_SHOT_CLAIM, &matchpb.ShotClaim{
		ShotSeq: p.seq, Weapon: weapon, Origin: p.pos, Direction: direction, RobotId: robotID, Distance: float32(length(sub(at, p.pos))),
	})
}

func errorCodes(t *testing.T, p *squadPlayer) []string {
	var codes []string
	for _, e := range received(t, p, matchpb.OpCode_OP_CODE_MATCH_ERROR, func() *matchpb.MatchError { return &matchpb.MatchError{} }) {
		codes = append(codes, e.Code)
	}
	return codes
}

func damagedBy(t *testing.T, p *squadPlayer, userID string) int {
	n := 0
	for _, d := range received(t, p, matchpb.OpCode_OP_CODE_ROBOT_DAMAGED, func() *matchpb.RobotDamaged { return &matchpb.RobotDamaged{} }) {
		if d.BySeat == seatOf(userID) {
			n++
		}
	}
	return n
}

// healthOf rend la dernière vie de userID annoncée à p, -1 sans annonce.
func healthOf(t *testing.T, p *squadPlayer, userID string) int32 {
	health := int32(-1)
	for _, u := range received(t, p, matchpb.OpCode_OP_CODE_SCORE_UPDATE, func() *matchpb.ScoreUpdate { return &matchpb.ScoreUpdate{} }) {
		if u.Seat == seatOf(userID) {
			health = u.Health
		}
	}
	return health
}

func downedStates(t *testing.T, p *squadPlayer, userID string) []*matchpb.DownedState {
	var out []*matchpb.DownedState
	for _, d := range received(t, p, matchpb.OpCode_OP_CODE_DOWNED_STATE, func() *matchpb.DownedState { return &matchpb.DownedState{} }) {
		if d.Seat == seatOf(userID) {
			out = append(out, d)
		}
	}
	return out
}

// robotShot fait tirer le robot sur target ; target déclare le tir touché ou bloqué.
func robotShot(t *testing.T, matchID string, host, target *squadPlayer, robotID, seq uint32, blocked bool) {
	t.Helper()
	host.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: robotID, TargetUserId: target.id(), Muzzle: robotTarget, ShotSeq: seq})
	time.Sleep(300 * time.Millisecond)
	target.send(t, matchID, matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: robotID, ShotSeq: seq, Blocked: blocked})
	time.Sleep(300 * time.Millisecond)
}

// hurt fait tirer les robots un à un sur target jusqu'à ce que sa vie passe sous below.
func hurt(t *testing.T, matchID string, host, target *squadPlayer, spawns []*matchpb.RobotSpawn, below int32) {
	t.Helper()
	for round := uint32(1); round <= 5; round++ {
		for _, spawn := range spawns {
			if health := healthOf(t, target, target.id()); health >= 0 && health < below {
				return
			}
			robotShot(t, matchID, host, target, spawn.RobotId, round, false)
		}
		time.Sleep(4 * time.Second) // pause entre deux tirs et nouvelle visée
	}
	t.Fatalf("vie de %s toujours à %d", target.id(), healthOf(t, target, target.id()))
}

// B1 : un joueur à terre qui coupe son socket reste à terre ; il meurt au bout de 45 s, sa
// série se termine et le règlement du groupe l'enregistre (ADR 0008, point 7).
func TestSquadDownedPlayerWhoLeavesStillDiesEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquadWith(t, "downed-leaves", func(i int, s *Session) {
		if i == 1 {
			seedState(t, s.UserID, 0, 5, 500, 2)
		}
	})
	host, downed := players[0], players[1]
	spawns := startEncounter(t, matchID, host)
	time.Sleep(time.Second)
	hurt(t, matchID, host, downed, spawns, 1)
	downed.rt.Close()
	err := WaitFor(60*time.Second, func() error {
		for _, d := range downedStates(t, host, downed.id()) {
			if d.RemainingMs == 0 && d.ReviveProgress == 0 {
				return nil
			}
		}
		return fmt.Errorf("mort de %s jamais annoncée", downed.id())
	})
	if err != nil {
		t.Fatal(err)
	}
	for i, spawn := range spawns {
		destroy(t, matchID, players[[]int{0, 2, 3}[i%3]], spawn)
	}
	query := fmt.Sprintf(`SELECT streak_kills, streak_score, streak_groups,
		(SELECT count(*) FROM encounters WHERE user_id = '%[1]s' AND match_id = '%[2]s' AND status = 'completed')
		FROM player_state WHERE user_id = '%[1]s'`, downed.id(), matchID)
	if err := WaitFor(20*time.Second, func() error {
		if got := sqlExec(t, query); got != "0|0|0|1" {
			return fmt.Errorf("série et règlement du joueur mort hors ligne : %s, attendu 0|0|0|1", got)
		}
		return nil
	}); err != nil {
		t.Fatal(err)
	}
}

// PlayerState.in_cover : la vie ne remonte qu'à couvert (ADR 0008, point 2).
func TestSquadRegenerationNeedsCoverEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "cover")
	spawns := startEncounter(t, matchID, players[0])
	time.Sleep(1500 * time.Millisecond)
	target := players[1]
	hurt(t, matchID, players[0], target, spawns, 50)
	hurtAt := healthOf(t, target, target.id())
	stream := func(cover bool, d time.Duration) {
		for end := time.Now().Add(d); time.Now().Before(end); time.Sleep(100 * time.Millisecond) {
			target.send(t, matchID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Position: target.pos, InCover: cover})
		}
	}
	stream(false, 6*time.Second) // régénération après 4 s sans dégât
	if health := healthOf(t, target, target.id()); health != hurtAt {
		t.Fatalf("vie %d → %d à découvert", hurtAt, health)
	}
	stream(true, 3*time.Second)
	if health := healthOf(t, target, target.id()); health <= hurtAt {
		t.Fatalf("vie %d → %d à couvert", hurtAt, health)
	}
}

// N5 : shot_seq repart à chaque connexion, y compris une reconnexion dans les 30 s (ADR
// 0008, point 6).
func TestSquadShotSeqRestartsOnReconnectEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "reconnect-seq")
	spawns := startEncounter(t, matchID, players[0])
	p := players[1]
	for i := 0; i < 2; i++ {
		p.shootAt(t, matchID, spawns[i].RobotId, matchpb.WeaponId_PISTOL, robotTarget, toward(p.pos, robotTarget))
		time.Sleep(400 * time.Millisecond)
	}
	p.rt.Close()
	rt, err := nakama.Connect(p.session)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(rt.Close)
	if p.rt = rt; rt.Join(matchID) != nil {
		t.Fatal("reconnexion refusée")
	}
	p.send(t, matchID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Position: p.pos})
	p.seq = 0 // appli redémarrée
	p.shootAt(t, matchID, spawns[2].RobotId, matchpb.WeaponId_PISTOL, robotTarget, toward(p.pos, robotTarget))
	time.Sleep(time.Second)
	if damagedBy(t, p, p.id()) != 1 {
		t.Errorf("tir n° 1 après reconnexion : erreurs %v", errorCodes(t, p))
	}
}

// B2 : un robot que l'hôte ne place pas est retiré au bout de 10 s ; le groupe se termine
// quand les robots placés sont détruits (ADR 0008, point 4).
func TestSquadUnplacedRobotIsWithdrawnEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "unplaced")
	host := players[0]
	host.send(t, matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 30})
	var wave *matchpb.WaveState
	await(t, "composition du groupe", func() bool { wave = lastWave(t, host, matchpb.MatchPhase_ENCOUNTER); return wave != nil })
	placed, missing := wave.Spawns[:len(wave.Spawns)-1], wave.Spawns[len(wave.Spawns)-1]
	report, snapshot := &matchpb.PlacementReport{}, &matchpb.RobotSnapshot{Tick: 1}
	for _, spawn := range placed {
		report.Robots = append(report.Robots, &matchpb.RobotPlacement{RobotId: spawn.RobotId, Position: robotTarget})
		snapshot.Robots = append(snapshot.Robots, &matchpb.RobotPose{RobotId: spawn.RobotId, Position: robotTarget})
	}
	host.send(t, matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, report)
	host.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, snapshot)
	time.Sleep(time.Second)
	for i, spawn := range placed {
		destroy(t, matchID, players[i%len(players)], spawn)
	}
	if err := WaitFor(15*time.Second, func() error {
		if lastWave(t, players[1], matchpb.MatchPhase_INTERMISSION) == nil {
			return fmt.Errorf("groupe jamais terminé, robot %d jamais placé", missing.RobotId)
		}
		return nil
	}); err != nil {
		t.Fatal(err)
	}
	withdrawn := false
	for _, state := range waves(t, players[1]) {
		if state.Phase == matchpb.MatchPhase_ENCOUNTER && len(state.Spawns) == len(placed) {
			withdrawn = true
		}
	}
	rows := sqlExec(t, fmt.Sprintf(`SELECT count(*) FROM encounters WHERE match_id = '%s' AND status = 'completed'`, matchID))
	if !withdrawn || rows != "4" {
		t.Errorf("WaveState sans le robot retiré : %v, %s lignes réglées", withdrawn, rows)
	}
}

// B2 : un hôte qui n'envoie aucun PlacementReport 20 s après l'entrée en SCANNING est
// remplacé par le membre connecté suivant (ADR 0008, point 4).
func TestSquadSilentHostIsReplacedEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "silent-host")
	var migration *matchpb.HostMigration
	if err := WaitFor(25*time.Second, func() error {
		found := received(t, players[2], matchpb.OpCode_OP_CODE_HOST_MIGRATION, func() *matchpb.HostMigration { return &matchpb.HostMigration{} })
		if len(found) == 0 {
			return fmt.Errorf("aucune migration d'hôte")
		}
		migration = found[0]
		return nil
	}); err != nil {
		t.Fatal(err)
	}
	if migration.NewHostSeat != 2 {
		t.Fatalf("nouvel hôte au siège %d, attendu 2", migration.NewHostSeat)
	}
	players[1].send(t, matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 30})
	await(t, "composition par le nouvel hôte", func() bool { return lastWave(t, players[3], matchpb.MatchPhase_ENCOUNTER) != nil })
}

// B3 : une rafale de 400 messages d'un client ne ferme le socket d'aucun autre (ADR 0008,
// point 10).
func TestSquadBurstClosesNoOtherSocketEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "burst")
	sender := players[2]
	for i := 0; i < 400; i++ {
		switch {
		case i < 200:
			sender.send(t, matchID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Tick: uint32(i), Position: sender.pos})
		case i < 300:
			sender.send(t, matchID, matchpb.OpCode_OP_CODE_COLOC_SAMPLE, &matchpb.ColocSample{Still: true})
		case i < 350:
			sender.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, &matchpb.RobotSnapshot{Tick: uint32(i)})
		default:
			sender.send(t, matchID, matchpb.OpCode_OP_CODE_PICKUP_CLAIM, &matchpb.PickupClaim{PickupId: 99})
		}
	}
	time.Sleep(3 * time.Second)
	for i, p := range players {
		if i != 2 && p.rt.Closed() {
			t.Errorf("socket du joueur %d fermé par la rafale du joueur 2", i)
		}
	}
	before := len(received(t, players[3], matchpb.OpCode_OP_CODE_COLOC_SAMPLE, func() *matchpb.ColocSample { return &matchpb.ColocSample{} }))
	players[0].send(t, matchID, matchpb.OpCode_OP_CODE_COLOC_SAMPLE, &matchpb.ColocSample{})
	await(t, "relais après la rafale", func() bool {
		return len(received(t, players[3], matchpb.OpCode_OP_CODE_COLOC_SAMPLE, func() *matchpb.ColocSample { return &matchpb.ColocSample{} })) > before
	})
}

// N3 : un saut de 80 m entre deux PlayerState n'est pas retenu pour les contrôles de
// distance ; un pas normal l'est (ADR 0008, point 11).
func TestSquadSpeedIsCappedEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "speed")
	spawns := startEncounter(t, matchID, players[0])
	p := players[1]
	far := &matchpb.Vec3{X: 83, Y: 1.5}
	p.send(t, matchID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Tick: 2, Position: far})
	time.Sleep(200 * time.Millisecond)
	p.pos = far
	p.shootAt(t, matchID, spawns[0].RobotId, matchpb.WeaponId_PISTOL, robotTarget, toward(far, robotTarget))
	time.Sleep(time.Second)
	if codes := errorCodes(t, p); damagedBy(t, p, p.id()) != 0 || len(codes) != 1 || codes[0] != "IMPLAUSIBLE_DISTANCE" {
		t.Fatalf("tir après un saut de 80 m : %d admis, erreurs %v", damagedBy(t, p, p.id()), codes)
	}
	near := &matchpb.Vec3{X: 3.5, Y: 1.5}
	p.send(t, matchID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Tick: 3, Position: near})
	time.Sleep(200 * time.Millisecond)
	p.pos = near
	p.shootAt(t, matchID, spawns[0].RobotId, matchpb.WeaponId_PISTOL, robotTarget, toward(near, robotTarget))
	await(t, "tir après un pas de 50 cm", func() bool { return damagedBy(t, p, p.id()) == 1 })
}

// N4 : dix RobotFireIntent simultanés d'un même robot ne valent qu'une rafale (ADR 0008,
// point 11, cadence et temps de visée de robots.json).
func TestSquadRobotFireCadenceEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "robot-cadence")
	spawns := startEncounter(t, matchID, players[0])
	host, target := players[0], players[1]
	time.Sleep(1500 * time.Millisecond) // temps de visée (2 s au plus) écoulé depuis le placement
	robot := spawns[0]
	for seq := uint32(1); seq <= 10; seq++ {
		host.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_FIRE_INTENT, &matchpb.RobotFireIntent{RobotId: robot.RobotId, TargetUserId: target.id(), Muzzle: robotTarget, ShotSeq: seq})
	}
	time.Sleep(400 * time.Millisecond)
	for seq := uint32(1); seq <= 10; seq++ {
		target.send(t, matchID, matchpb.OpCode_OP_CODE_DAMAGE_REPORT, &matchpb.DamageReport{RobotId: robot.RobotId, ShotSeq: seq})
	}
	time.Sleep(time.Second)
	burst := map[matchpb.RobotType]int32{matchpb.RobotType_SCOUT: 1 * 8, matchpb.RobotType_SOLDIER: 3 * 6, matchpb.RobotType_BRUTE: 30, matchpb.RobotType_MARKSMAN: 45}
	if health := healthOf(t, target, target.id()); health < 100-burst[robot.Type] {
		t.Errorf("vie %d après dix tirs simultanés d'un %v, au plus une rafale attendue (%d)", health, robot.Type, 100-burst[robot.Type])
	}
}

// N9 : un tir dont la direction ne pointe pas vers le robot visé est refusé (ADR 0008,
// point 11).
func TestSquadShotDirectionIsCheckedEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "direction")
	spawns := startEncounter(t, matchID, players[0])
	p := players[1]
	away := toward(robotTarget, p.pos)
	p.shootAt(t, matchID, spawns[0].RobotId, matchpb.WeaponId_ASSAULT_RIFLE, robotTarget, away) // arme verrouillée : la direction est jugée avant
	time.Sleep(time.Second)
	if codes := errorCodes(t, p); damagedBy(t, p, p.id()) != 0 || len(codes) != 1 || codes[0] != "IMPLAUSIBLE_DISTANCE" {
		t.Fatalf("tir dans la direction opposée : %d admis, erreurs %v", damagedBy(t, p, p.id()), codes)
	}
	time.Sleep(400 * time.Millisecond)
	p.shootAt(t, matchID, spawns[0].RobotId, matchpb.WeaponId_PISTOL, robotTarget, toward(p.pos, robotTarget))
	await(t, "tir vers le robot", func() bool { return damagedBy(t, p, p.id()) == 1 })
}

// N2 : alterner les armes ne cumule pas leurs cadences : un tir d'une autre arme moins de
// switch_time_s (moins la tolérance réseau) après le dernier tir admis est refusé (ADR
// 0008, point 3).
//
// Le test ne mesure aucune durée de son côté : il lit l'horloge du match. Chaque paire de
// tirs de deux armes différentes est encadrée par deux ColocSample, que le serveur date de
// l'instant du pas qui les traite (server_time_ms) ; les messages d'un client sont traités
// dans l'ordre, donc chaque tir l'est entre ces deux dates. Un message de code inconnu suit
// chaque tir : le MatchError INVALID_MESSAGE qu'il vaut sépare les réponses tir par tir.
// La règle est violée si deux tirs admis consécutifs, d'armes différentes, tiennent selon
// ces dates dans moins de 0,2 s, quelle que soit la charge de la machine.
func TestSquadWeaponSwitchCadenceEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquadWith(t, "switch", func(i int, s *Session) {
		if i == 1 {
			seedState(t, s.UserID, 8400, 0, 0, 0) // niveau 8 : les trois armes
		}
	})
	spawns := startEncounter(t, matchID, players[0])
	p, observer := players[1], players[2]
	const (
		separator = matchpb.OpCode(99) // code inconnu : un MatchError INVALID_MESSAGE
		// switch_time_s (0,5 s) moins la tolérance (0,3 s), en millisecondes. server_time_ms
		// est tronqué à la milliseconde : un écart réel de 200 ms en donne au moins 199.
		minGapMs = 199
		maxPairs = 20
		wanted   = 3 // paires où la règle a dû refuser le second tir
	)
	type shot struct {
		weapon        matchpb.WeaponId
		robot         uint32
		code          string // "" : admis
		before, after uint64 // le tir a été traité entre ces deux dates du match (ms)
	}
	var shots []shot
	colocs, separators := 0, 0
	// stamp fait dater un message par le serveur.
	stamp := func() {
		colocs++
		p.send(t, matchID, matchpb.OpCode_OP_CODE_COLOC_SAMPLE, &matchpb.ColocSample{})
	}
	// stamps rend les deux dernières dates, lues par un autre joueur.
	stamps := func() (uint64, uint64) {
		var dates []uint64
		await(t, "datation par le serveur", func() bool {
			dates = nil
			for _, sample := range received(t, observer, matchpb.OpCode_OP_CODE_COLOC_SAMPLE, func() *matchpb.ColocSample { return &matchpb.ColocSample{} }) {
				if sample.FromUserId == p.id() {
					dates = append(dates, sample.ServerTimeMs)
				}
			}
			return len(dates) == colocs
		})
		return dates[colocs-2], dates[colocs-1]
	}
	// outcomes rend la réponse à chaque tir envoyé : "" s'il est admis, le code sinon.
	outcomes := func() []string {
		var out []string
		await(t, "réponses aux tirs", func() bool {
			out = nil
			pending := ""
			for _, code := range errorCodes(t, p) {
				if code == "INVALID_MESSAGE" {
					out, pending = append(out, pending), ""
				} else {
					pending = code
				}
			}
			return len(out) == separators
		})
		return out
	}
	report := func() string {
		var b strings.Builder
		admitted := 0
		for i, s := range shots {
			if s.code == "" {
				admitted++
			}
			fmt.Fprintf(&b, "\n  tir %d : %v sur le robot %d, réponse %q, traité entre %d et %d ms", i+1, s.weapon, s.robot, s.code, s.before, s.after)
		}
		return fmt.Sprintf("%d tir(s) admis sur %d, écart minimal entre deux armes %d ms ; erreurs %v%s", admitted, len(shots), minGapMs, errorCodes(t, p), b.String())
	}
	dead := map[uint32]bool{}
	exercised := 0
	for pair := 0; pair < maxPairs && exercised < wanted; pair++ {
		robot := uint32(0)
		for i := range spawns {
			if id := spawns[(pair+i)%len(spawns)].RobotId; !dead[id] {
				robot = id
				break
			}
		}
		if robot == 0 {
			break
		}
		// Pistolet et fusil d'assaut (le fusil de précision détruirait vite les robots),
		// dans un ordre qui alterne : le premier tir d'une paire change aussi d'arme.
		weapons := []matchpb.WeaponId{matchpb.WeaponId_PISTOL, matchpb.WeaponId_ASSAULT_RIFLE}
		if pair%2 == 1 {
			weapons[0], weapons[1] = weapons[1], weapons[0]
		}
		// Six messages envoyés d'affilée : date, tir, séparateur, tir, séparateur, date.
		stamp()
		for _, weapon := range weapons {
			p.shootAt(t, matchID, robot, weapon, robotTarget, toward(p.pos, robotTarget))
			separators++
			p.send(t, matchID, separator, &matchpb.ColocSample{})
		}
		stamp()
		before, after := stamps()
		codes := outcomes()
		first := shot{weapons[0], robot, codes[len(codes)-2], before, after}
		second := shot{weapons[1], robot, codes[len(codes)-1], before, after}
		shots = append(shots, first, second)
		for _, s := range []shot{first, second} {
			switch s.code {
			case "RATE_LIMITED":
				t.Fatalf("limite de débit des messages atteinte, le test envoie trop vite : %s", report())
			case "ROBOT_DESTROYED", "UNKNOWN_ROBOT":
				dead[s.robot] = true
			}
		}
		if first.code == "" && after-before < minGapMs && !dead[robot] && second.code != "WRONG_PHASE" {
			exercised++
		}
		// Sous la limite de débit (30 messages par seconde) : six messages par paire.
		// Cette pause ne règle aucun résultat : les dates viennent du serveur.
		time.Sleep(250 * time.Millisecond)
	}
	// Deux tirs admis consécutifs d'armes différentes : au moins 0,2 s d'écart.
	var last *shot
	for i := range shots {
		s := &shots[i]
		if s.code != "" {
			continue
		}
		if last != nil && last.weapon != s.weapon && s.after-last.before < minGapMs {
			t.Errorf("tirs admis de %v puis de %v en moins de %d ms (traités entre %d et %d) : %s", last.weapon, s.weapon, minGapMs, last.before, s.after, report())
		}
		last = s
	}
	if exercised < wanted {
		t.Fatalf("%d paire(s) seulement où le premier tir était admis et le second traité moins de %d ms après : %s", exercised, minGapMs, report())
	}
	for _, s := range shots {
		if s.code != "" && s.code != "FIRE_RATE" && s.code != "ROBOT_DESTROYED" && s.code != "UNKNOWN_ROBOT" {
			t.Errorf("tir refusé pour une autre raison que la cadence : %s", report())
			break
		}
	}
}

// N6 : tout membre d'un match ouvert obtient un jeton de ce match, même quand le créateur
// est parti (ADR 0008, point 8).
func TestSquadTokenForAnyMemberEndToEnd(t *testing.T) {
	t.Parallel()
	host, guest, third := login(t, "member-token-host"), login(t, "member-token-guest"), login(t, "member-token-third")
	created := call(t, host, "rpc_create_squad", `{"cell":"`+sampleCell+`"}`)
	matchID := created["match_id"].(string)
	if out := call(t, guest, "rpc_join_squad", `{"join_token":"`+created["join_token"].(string)+`"}`); out["match_id"] != matchID {
		t.Fatalf("rpc_join_squad : %v", out)
	}
	sockets := map[*Session]*Realtime{}
	for _, s := range []*Session{host, guest} {
		rt, err := nakama.Connect(s)
		if err != nil || rt.Join(matchID) != nil {
			t.Fatalf("entrée de %s : %v", s.UserID, err)
		}
		t.Cleanup(rt.Close)
		sockets[s] = rt
	}
	again := call(t, guest, "rpc_create_squad", `{"cell":"`+sampleCell+`"}`)
	if again["match_id"] != matchID {
		t.Fatalf("jeton d'un membre qui n'a pas créé l'escouade : %v, attendu le match %s", again, matchID)
	}
	sockets[host].Close()
	again = call(t, guest, "rpc_create_squad", `{"cell":"`+sampleCell+`"}`)
	if again["match_id"] != matchID || call(t, third, "rpc_join_squad", `{"join_token":"`+again["join_token"].(string)+`"}`)["match_id"] != matchID {
		t.Fatalf("jeton après le départ du créateur : %v", again)
	}
}
