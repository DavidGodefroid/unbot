//go:build integration

package itest

import (
	"fmt"
	"math"
	"regexp"
	"strings"
	"sync"
	"testing"
	"time"

	"google.golang.org/protobuf/proto"
	"google.golang.org/protobuf/reflect/protoreflect"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// squadPlayer est un téléphone simulé : session, socket temps réel, position.
type squadPlayer struct {
	session *Session
	rt      *Realtime
	pos     *matchpb.Vec3
	seq     uint32
}

// userSeats retient le siège de chaque joueur d'une escouade ouverte par openSquad : les
// événements ne portent que des sièges (ADR 0010, amendement).
var userSeats sync.Map

// seatOf rend le siège de userID dans son escouade, 0 s'il n'en a pas.
func seatOf(userID string) uint32 {
	seat, _ := userSeats.Load(userID)
	s, _ := seat.(uint32)
	return s
}

func (p *squadPlayer) send(t *testing.T, matchID string, op matchpb.OpCode, msg proto.Message) {
	t.Helper()
	if err := p.rt.Send(matchID, int64(op), msg); err != nil {
		t.Fatalf("envoi %v : %v", op, err)
	}
}

// received décode les messages d'un code reçus par le joueur. Les événements du pas (3, 6,
// 7, 8, 13) arrivent dans les ServerFrame (ADR 0010, point 5) : ils y sont lus.
func received[T proto.Message](t *testing.T, p *squadPlayer, op matchpb.OpCode, factory func() T) []T {
	t.Helper()
	var out []T
	events := map[matchpb.OpCode]bool{3: true, 6: true, 7: true, 8: true, 13: true}
	want := factory().ProtoReflect().Descriptor().FullName()
	for _, data := range p.rt.Received() {
		switch {
		case data.GetOpCode() == int64(op):
			msg := factory()
			if err := proto.Unmarshal(data.GetData(), msg); err != nil {
				t.Fatal(err)
			}
			out = append(out, msg)
		case data.GetOpCode() == int64(matchpb.OpCode_OP_CODE_SERVER_FRAME) && events[op]:
			frame := &matchpb.ServerFrame{}
			if err := proto.Unmarshal(data.GetData(), frame); err != nil {
				t.Fatal(err)
			}
			frame.ProtoReflect().Range(func(field protoreflect.FieldDescriptor, v protoreflect.Value) bool {
				for i := 0; field.IsList() && field.Message().FullName() == want && i < v.List().Len(); i++ {
					out = append(out, v.List().Get(i).Message().Interface().(T)) //nolint:forcetypeassert // type de la liste vérifié
				}
				return true
			})
		}
	}
	return out
}

func waves(t *testing.T, p *squadPlayer) []*matchpb.WaveState {
	return received(t, p, matchpb.OpCode_OP_CODE_WAVE_STATE, func() *matchpb.WaveState { return &matchpb.WaveState{} })
}

func kills(t *testing.T, p *squadPlayer) []*matchpb.KillConfirmed {
	return received(t, p, matchpb.OpCode_OP_CODE_KILL_CONFIRMED, func() *matchpb.KillConfirmed { return &matchpb.KillConfirmed{} })
}

// await attend que cond soit vraie, au plus 10 s.
func await(t *testing.T, what string, cond func() bool) {
	t.Helper()
	if err := WaitFor(10*time.Second, func() error {
		if cond() {
			return nil
		}
		return fmt.Errorf("toujours pas : %s", what)
	}); err != nil {
		t.Fatal(err)
	}
}

func lastWave(t *testing.T, p *squadPlayer, phase matchpb.MatchPhase) *matchpb.WaveState {
	states := waves(t, p)
	for i := len(states) - 1; i >= 0; i-- {
		if states[i].Phase == phase {
			return states[i]
		}
	}
	return nil
}

// openSquad crée une escouade de quatre joueurs connectés au match, chacun à 3 m des
// autres, et attend le scan du premier groupe.
func openSquad(t *testing.T, label string) (string, []*squadPlayer) {
	t.Helper()
	return openSquadWith(t, label, nil)
}

// openSquadWith est openSquad, avec setup appelé pour chaque joueur avant tout RPC
// d'escouade (son état en base, par exemple).
func openSquadWith(t *testing.T, label string, setup func(i int, s *Session)) (string, []*squadPlayer) {
	t.Helper()
	positions := []*matchpb.Vec3{{Y: 1.5}, {X: 3, Y: 1.5}, {Y: 1.5, Z: -3}, {X: -3, Y: 1.5}}
	var players []*squadPlayer
	for i, pos := range positions {
		players = append(players, &squadPlayer{session: login(t, fmt.Sprintf("%s-%d", label, i)), pos: pos})
		if setup != nil {
			setup(i, players[i].session)
		}
	}
	created := call(t, players[0].session, "rpc_create_squad", `{"cell":"`+sampleCell+`"}`)
	matchID, token := created["match_id"].(string), created["join_token"].(string)
	node, err := ComposeNodeName()
	if matchID == "" || token == "" || created["api_version"] != "1.0" || err != nil || !strings.HasSuffix(matchID, "."+node) {
		t.Fatalf("rpc_create_squad : %v", created)
	}
	for i, p := range players {
		if i > 0 { // un jeton par entrée : il est à usage unique (ADR 0011)
			if out := call(t, p.session, "rpc_join_squad", `{"join_token":"`+token+`"}`); out["match_id"] != matchID {
				t.Fatalf("rpc_join_squad : %v", out)
			}
			token = call(t, players[0].session, "rpc_create_squad", `{}`)["join_token"].(string)
		}
		rt, err := nakama.Connect(p.session)
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(rt.Close)
		if p.rt = rt; rt.Join(matchID) != nil {
			t.Fatalf("entrée de %s dans le match", p.session.UserID)
		}
	}
	// Escouade pleine : ni place par jeton, ni entrée directe par le socket.
	extra := login(t, label+"-extra")
	if out := call(t, extra, "rpc_join_squad", `{"join_token":"`+token+`"}`); out["error"].(map[string]any)["code"] != "SQUAD_FULL" {
		t.Errorf("cinquième joueur : %v", out)
	}
	if rt, err := nakama.Connect(extra); err == nil {
		if rt.Join(matchID) == nil {
			t.Error("entrée dans le match sans place acceptée")
		}
		rt.Close()
	}
	await(t, "scan du premier groupe", func() bool { return lastWave(t, players[0], matchpb.MatchPhase_SCANNING) != nil })
	// SquadRoster (ADR 0010, point 2) : chacun connaît les quatre sièges et l'hôte.
	for i, p := range players {
		await(t, "sièges de l'escouade", func() bool {
			roster := lastRoster(t, p)
			return len(roster.GetSeats()) == 4 && roster.GetHostSeat() == 1 && roster.GetSeats()[i].GetUserId() == p.session.UserID &&
				roster.GetSeats()[i].GetSeat() == uint32(i+1) //nolint:gosec // quatre joueurs
		})
		userSeats.Store(p.session.UserID, uint32(i+1)) //nolint:gosec // quatre joueurs
	}
	for _, p := range players {
		p.send(t, matchID, matchpb.OpCode_OP_CODE_PLAYER_STATE, &matchpb.PlayerState{Tick: 1, Position: p.pos})
	}
	return matchID, players
}

// lastRoster rend le dernier SquadRoster reçu par p, nil sans annonce.
func lastRoster(t *testing.T, p *squadPlayer) *matchpb.SquadRoster {
	all := received(t, p, matchpb.OpCode_OP_CODE_SQUAD_ROSTER, func() *matchpb.SquadRoster { return &matchpb.SquadRoster{} })
	if len(all) == 0 {
		return nil
	}
	return all[len(all)-1]
}

var robotTarget = &matchpb.Vec3{Z: 5}

// startEncounter envoie la surface de l'hôte, place les robots à 5 m et attend la fin de
// leur arrivée. Rend les robots du groupe.
func startEncounter(t *testing.T, matchID string, host *squadPlayer) []*matchpb.RobotSpawn {
	t.Helper()
	host.send(t, matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, &matchpb.PlacementReport{PlayableAreaM2: 30})
	var wave *matchpb.WaveState
	await(t, "composition du groupe", func() bool {
		wave = lastWave(t, host, matchpb.MatchPhase_ENCOUNTER)
		return wave != nil
	})
	report := &matchpb.PlacementReport{}
	snapshot := &matchpb.RobotSnapshot{Tick: 42}
	for _, spawn := range wave.Spawns {
		report.Robots = append(report.Robots, &matchpb.RobotPlacement{RobotId: spawn.RobotId, Position: robotTarget})
		snapshot.Robots = append(snapshot.Robots, &matchpb.RobotPose{RobotId: spawn.RobotId, Position: robotTarget, State: matchpb.RobotState_ADVANCING})
	}
	host.send(t, matchID, matchpb.OpCode_OP_CODE_PLACEMENT_REPORT, report)
	host.send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, snapshot)
	time.Sleep(time.Second)
	return wave.Spawns
}

// destroy fait détruire le robot par le joueur : tirs au pistolet, au point faible,
// à la cadence de l'arme, distance calculée depuis sa position.
func destroy(t *testing.T, matchID string, p *squadPlayer, spawn *matchpb.RobotSpawn) {
	t.Helper()
	health := map[matchpb.RobotType]int{matchpb.RobotType_SCOUT: 40, matchpb.RobotType_SOLDIER: 100, matchpb.RobotType_BRUTE: 250, matchpb.RobotType_MARKSMAN: 80}[spawn.Type]
	if health == 0 {
		t.Fatalf("type inconnu : %v", spawn.Type)
	}
	dx, dy, dz := float64(robotTarget.X-p.pos.X), float64(robotTarget.Y-p.pos.Y), float64(robotTarget.Z-p.pos.Z)
	distance := float32(math.Sqrt(dx*dx + dy*dy + dz*dz))
	for shot := 0; shot < (health+39)/40; shot++ {
		if p.seq > 0 && p.seq%12 == 0 {
			time.Sleep(time.Second) // chargeur de 12 vide : pause du rechargement (1,2 s)
		}
		p.seq++
		p.send(t, matchID, matchpb.OpCode_OP_CODE_SHOT_CLAIM, &matchpb.ShotClaim{
			ShotSeq: p.seq, Weapon: matchpb.WeaponId_PISTOL, Origin: p.pos, Direction: toward(p.pos, robotTarget),
			RobotId: spawn.RobotId, WeakPoint: true, Distance: distance,
		})
		time.Sleep(400 * time.Millisecond)
	}
}

// expectedScores rend, pour chaque joueur, les points attendus d'après les KillConfirmed
// (points au tireur, 30 % arrondis au plus proche aux autres) et ses kills ; il vérifie au
// passage que les points du tireur suivent sa série (25 ou 10, puis +10 % par robot).
func expectedScores(t *testing.T, players []*squadPlayer, confirmed []*matchpb.KillConfirmed, types map[uint32]matchpb.RobotType) (points, killCount map[string]int64) {
	t.Helper()
	base := map[matchpb.RobotType]int64{matchpb.RobotType_SCOUT: 10, matchpb.RobotType_SOLDIER: 25, matchpb.RobotType_BRUTE: 60, matchpb.RobotType_MARKSMAN: 100}
	user := func(seat uint32) string { return players[seat-1].session.UserID } // siège i+1 : joueur i (openSquad)
	points, killCount = map[string]int64{}, map[string]int64{}
	for _, k := range confirmed {
		if k.ByUserId != "" || len(k.AssistUserIds) > 0 {
			t.Errorf("identifiants dans un KillConfirmed : %v", k)
		}
		shooter := user(k.BySeat)
		want := (base[types[k.RobotId]]*(10000+1000*killCount[shooter]) + 5000) / 10000
		if int64(k.Points) != want {
			t.Errorf("robot %d : %d points, attendu %d", k.RobotId, k.Points, want)
		}
		points[shooter] += int64(k.Points)
		killCount[shooter]++
		for _, seat := range k.AssistSeats {
			points[user(seat)] += (int64(k.Points)*3000 + 5000) / 10000
		}
	}
	return points, killCount
}

// checkSettlement attend le règlement du groupe et vérifie les invariants de l'ADR 0005 :
// une ligne « completed » par joueur et par groupe, rattachée au match ; expérience et
// série égales à la somme des points crédités ; kills et groupes détruits.
func checkSettlement(t *testing.T, matchID string, players []*squadPlayer, points, killCount map[string]int64) {
	t.Helper()
	var ids []string
	for _, p := range players {
		ids = append(ids, "'"+p.session.UserID+"'")
	}
	query := fmt.Sprintf(`SELECT p.user_id, p.xp, p.streak_score, p.streak_kills, p.streak_groups, p.total_kills, p.best_streak,
		(SELECT count(*) FROM encounters e WHERE e.user_id = p.user_id AND e.match_id = '%[1]s' AND e.status = 'completed'),
		(SELECT COALESCE(sum((e.result->'output'->>'points')::bigint), 0) FROM encounters e WHERE e.user_id = p.user_id AND e.status = 'completed')
		FROM player_state p WHERE p.user_id IN (%[2]s) ORDER BY p.user_id`, matchID, strings.Join(ids, ","))
	var want []string
	for _, p := range players {
		id := p.session.UserID
		want = append(want, fmt.Sprintf("%s|%d|%d|%d|1|%d|%d|1|%d", id, points[id], points[id], killCount[id], killCount[id], points[id], points[id]))
	}
	sortStrings(want)
	expected := strings.Join(want, "\n")
	var got string
	err := WaitFor(20*time.Second, func() error {
		if got = sqlExec(t, query); got != expected {
			return fmt.Errorf("règlement :\n%s\nattendu :\n%s", got, expected)
		}
		return nil
	})
	if err != nil {
		t.Fatal(err)
	}
}

func sortStrings(values []string) {
	for i := range values {
		for j := i + 1; j < len(values); j++ {
			if values[j] < values[i] {
				values[i], values[j] = values[j], values[i]
			}
		}
	}
}

// Critère automatique de M5 côté serveur : quatre téléphones simulés jouent un groupe
// jusqu'au bout, robots détruits par ShotClaim, crédits en base cohérents.
func TestSquadEncounterEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "squad")
	spawns := startEncounter(t, matchID, players[0])
	types := map[uint32]matchpb.RobotType{}
	for i, spawn := range spawns {
		types[spawn.RobotId] = spawn.Type
		destroy(t, matchID, players[i%len(players)], spawn)
	}
	await(t, "entracte après le dernier robot", func() bool {
		return lastWave(t, players[3], matchpb.MatchPhase_INTERMISSION) != nil
	})
	next := lastWave(t, players[3], matchpb.MatchPhase_INTERMISSION).NextWaveInMs
	confirmed := kills(t, players[1])
	if len(confirmed) != len(spawns) || next < 19000 || next > 40000 {
		t.Fatalf("%d kills pour %d robots, entracte %d ms", len(confirmed), len(spawns), next)
	}
	points, killCount := expectedScores(t, players, confirmed, types)
	checkSettlement(t, matchID, players, points, killCount)
}

// Même scénario, l'hôte perd le réseau au milieu du groupe : le membre le plus ancien
// reprend, avec le dernier RobotSnapshot, et le groupe se termine.
func TestSquadHostMigrationEndToEnd(t *testing.T) {
	t.Parallel()
	matchID, players := openSquad(t, "migration")
	spawns := startEncounter(t, matchID, players[0])
	types := map[uint32]matchpb.RobotType{}
	for _, spawn := range spawns {
		types[spawn.RobotId] = spawn.Type
	}
	destroy(t, matchID, players[1], spawns[0])
	players[0].rt.Close()
	var migration *matchpb.HostMigration
	await(t, "migration d'hôte", func() bool {
		found := received(t, players[2], matchpb.OpCode_OP_CODE_HOST_MIGRATION, func() *matchpb.HostMigration { return &matchpb.HostMigration{} })
		if len(found) > 0 {
			migration = found[0]
		}
		return migration != nil
	})
	if migration.NewHostUserId != "" || migration.NewHostSeat != 2 || migration.LastSnapshot.GetTick() != 42 || len(migration.LastSnapshot.GetRobots()) != len(spawns) {
		t.Fatalf("migration : %v", migration)
	}
	await(t, "sièges après la migration", func() bool {
		roster := lastRoster(t, players[2])
		return roster.GetHostSeat() == 2 && len(roster.GetSeats()) == 4 && !roster.GetSeats()[0].GetConnected()
	})
	players[1].send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, &matchpb.RobotSnapshot{Tick: 43, Robots: migration.LastSnapshot.GetRobots()})
	players[2].send(t, matchID, matchpb.OpCode_OP_CODE_ROBOT_SNAPSHOT, &matchpb.RobotSnapshot{Tick: 44})
	for i, spawn := range spawns[1:] {
		destroy(t, matchID, players[1+i%3], spawn)
	}
	await(t, "entracte après la migration", func() bool {
		return lastWave(t, players[3], matchpb.MatchPhase_INTERMISSION) != nil
	})
	errs := received(t, players[2], matchpb.OpCode_OP_CODE_MATCH_ERROR, func() *matchpb.MatchError { return &matchpb.MatchError{} })
	if len(errs) != 1 || errs[0].Code != "NOT_HOST" {
		t.Errorf("instantané d'un membre qui n'est pas l'hôte : %v", errs)
	}
	points, killCount := expectedScores(t, players, kills(t, players[3]), types)
	// L'hôte parti garde sa place 30 s : il est réglé avec le groupe (sans assistance après
	// son départ).
	checkSettlement(t, matchID, players, points, killCount)
}

// ADR 0011 : jeton en base64url sans remplissage, 43 caractères au plus, valable 2 minutes,
// consommé par la première entrée réussie ; l'entrée rejouée par le même joueur passe.
func TestSquadJoinTokensEndToEnd(t *testing.T) {
	t.Parallel()
	host, guest, late := login(t, "expiry-host"), login(t, "expiry-guest"), login(t, "expiry-late")
	created := call(t, host, "rpc_create_squad", `{}`)
	matchID, token := created["match_id"].(string), created["join_token"].(string)
	expires, err := time.Parse(time.RFC3339, created["join_token_expires_at"].(string))
	if !regexp.MustCompile(`^[A-Za-z0-9_-]{1,43}$`).MatchString(token) || err != nil || time.Until(expires) > 2*time.Minute || time.Until(expires) < 110*time.Second {
		t.Fatalf("jeton %q, échéance %v", token, created["join_token_expires_at"])
	}
	if rt, err := nakama.Connect(host); err != nil || rt.Join(matchID) != nil {
		t.Fatalf("hôte : %v", err)
	} else {
		t.Cleanup(rt.Close)
	}
	for payload, want := range map[string]string{`{"join_token":"inconnu"}`: "NOT_FOUND", `{}`: "INVALID_ARGUMENT"} {
		if out := call(t, guest, "rpc_join_squad", payload); out["error"].(map[string]any)["code"] != want {
			t.Errorf("%s : %v", payload, out)
		}
	}
	// EXPIRED (jeton de plus de 2 minutes) est vérifié par les tests unitaires du paquet
	// squad, horloge à la main : attendre 2 minutes ici dépasserait le délai de go test
	// (10 minutes) que la suite d'intégration frôle déjà.
	for _, user := range []*Session{guest, guest} {
		if out := call(t, user, "rpc_join_squad", `{"join_token":"`+token+`"}`); out["match_id"] != matchID {
			t.Fatalf("entrée de l'invité : %v", out)
		}
	}
	if out := call(t, late, "rpc_join_squad", `{"join_token":"`+token+`"}`); out["error"].(map[string]any)["code"] != "NOT_FOUND" {
		t.Errorf("jeton déjà consommé : %v", out)
	}
	again := call(t, host, "rpc_create_squad", `{}`)
	if again["match_id"] != matchID || again["join_token"] == token || call(t, late, "rpc_join_squad", `{"join_token":"`+again["join_token"].(string)+`"}`)["match_id"] != matchID {
		t.Errorf("nouveau jeton du même match : %v", again)
	}
}
