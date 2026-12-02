package encounter

import (
	"context"
	"encoding/json"
	"fmt"
	"reflect"
	"sync"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// Une réponse de rpc_request_encounter perdue, puis une redemande : la même rencontre est
// redélivrée telle quelle. Rien n'est abandonné : ni la série, ni l'arme prêtée, et le
// kill honnête à l'arme prêtée est accepté.
func TestRequestRedeliversTheOpenEncounter(t *testing.T) {
	f := newFixture(t)
	before := profile.State{UserID: player, XP: 300, Streak: score.Streak{Kills: 6, Score: 120, Groups: 2}, LoanedWeapons: []string{"SNIPER_RIFLE"}}
	f.store.players[player] = cloneState(&before)
	first, err := f.call(t, f.HandleRequestEncounter, player, smallRoom)
	if err != nil || code(first) != "" || show(first["wave"]) != "3" {
		t.Fatalf("première demande : %v, %v", first, err)
	}
	// Trois réponses perdues en une demi-heure : le client redemande, avec une autre
	// surface et sans cellule la dernière fois. La période de menace a changé entre-temps ;
	// la rencontre redélivrée garde la menace de son émission.
	for i, payload := range []string{smallRoom, `{"cell":"` + sampleCell + `","playable_area_m2":80,"device_tier":"C"}`, `{"playable_area_m2":12,"device_tier":"A"}`} {
		f.now = f.now.Add(9 * time.Minute)
		f.cells.threat = 5
		again, err := f.call(t, f.HandleRequestEncounter, player, payload)
		f.cells.threat = 3
		if err != nil || !reflect.DeepEqual(again, first) {
			t.Fatalf("redemande n° %d : %v, %v\nattendu la rencontre d'origine %v", i+1, again, err, first)
		}
	}
	if len(f.store.records) != 1 || !reflect.DeepEqual(f.state(player), before) || len(f.store.pending) != 0 {
		t.Fatalf("%d rencontre(s), état %+v : la redemande a changé quelque chose", len(f.store.records), f.state(player))
	}
	// Le kill à l'arme prêtée est accepté : la série et le prêt sont intacts.
	id := first["encounter_id"].(string)
	robots, kills, shots := f.store.records[id].Composition.Robots, "", 0
	for i, robot := range robots {
		// Une balle de précision au point faible vaut 240 : deux par Brute, une sinon.
		need := (f.Balance.Robots.Robots[robot.Type].Health + 239) / 240
		shots += need
		kills += fmt.Sprintf(`{"robot_id":%d,"weapon":"SNIPER_RIFLE","weak_point":true,"at_ms":%d},`, robot.RobotID, i)
	}
	summary := fmt.Sprintf(`{"encounter_id":%q,"duration_ms":%d,"shots_fired":%d,"kills":[%s]}`, id, shots*1500, shots, kills[:len(kills)-1])
	out, err := f.call(t, f.HandleCompleteEncounter, player, summary)
	if err != nil || code(out) != "" || f.state(player).Streak.Kills != 6+len(robots) || f.state(player).Streak.Groups != 3 || len(f.store.flags) != 0 {
		t.Errorf("kills à l'arme prêtée après trois redemandes : %v, %v, état %+v, signalements %+v", out, err, f.state(player), f.store.flags)
	}
	// Terminée : la demande suivante crée une autre rencontre, la quatrième de la série.
	next, _ := f.call(t, f.HandleRequestEncounter, player, smallRoom)
	if next["encounter_id"] == first["encounter_id"] || show(next["wave"]) != "4" || len(f.store.records) != 2 {
		t.Errorf("demande après la complétion : %v", next)
	}
}

// 60 demandes simultanées d'un compte neuf : une seule rencontre « issued », la même pour
// toutes, et une seule compte dans la limite horaire.
func TestConcurrentRequestsIssueOneEncounter(t *testing.T) {
	f := newFixture(t)
	bodies := make([]string, 60)
	var wg sync.WaitGroup
	for i := range bodies {
		wg.Go(func() {
			body, err := rpc.Call(context.Background(), f.HandleRequestEncounter, player, smallRoom)
			bodies[i] = fmt.Sprint(body, err)
		})
	}
	wg.Wait()
	for i, body := range bodies {
		if body != bodies[0] {
			t.Fatalf("demande n° %d : %s\nautre réponse que la première : %s", i, body, bodies[0])
		}
	}
	var out struct {
		EncounterID string `json:"encounter_id"`
	}
	if err := json.Unmarshal([]byte(bodies[0][:len(bodies[0])-len("<nil>")]), &out); err != nil || len(f.store.records) != 1 || f.store.records[out.EncounterID] == nil {
		t.Errorf("%d rencontre(s) pour 60 demandes simultanées (%v) : %s", len(f.store.records), err, bodies[0])
	}
}

// Une rencontre en cours mais échue est un abandon : la demande suivante la passe à
// « expired », termine la série, et délivre un premier groupe.
func TestRequestExpiresAnOverdueEncounter(t *testing.T) {
	f := newFixture(t)
	f.store.players[player] = &profile.State{XP: 300, BestStreak: 120, Streak: score.Streak{Kills: 6, Score: 120, Groups: 2}, LoanedWeapons: []string{"SNIPER_RIFLE"}}
	stale, _ := f.request(t, player)
	f.now = f.now.Add(time.Hour) // à l'heure juste, elle vaut encore
	if again, _ := f.request(t, player); again != stale {
		t.Fatalf("à l'échéance exacte : rencontre %s, attendu %s redélivrée", again, stale)
	}
	f.now = f.now.Add(time.Second)
	fresh, wave := f.request(t, player)
	state := f.state(player)
	if fresh == stale || wave != "1" || f.store.records[stale].Status != StatusExpired || f.store.records[fresh].Status != StatusIssued ||
		state.Streak != (score.Streak{}) || len(state.LoanedWeapons) != 0 || state.XP != 300 || state.BestStreak != 120 ||
		f.mirror.objects[player].Streak != (score.Streak{}) {
		t.Errorf("après l'échéance : rencontre %s vague %s, ancienne %s, état %+v", fresh, wave, f.store.records[stale].Status, state)
	}
	// À la limite horaire, l'abandon est constaté quand même, sans nouvelle rencontre.
	f = newFixture(t)
	f.Balance.Progression.Plausibility.MaxRequestsPerHour = 1
	f.store.players[player] = &profile.State{Streak: score.Streak{Kills: 6, Score: 120, Groups: 2}}
	stale = f.issue(player)
	f.store.records[stale].IssuedAt, f.store.records[stale].ExpiresAt = f.now.Add(-30*time.Minute), f.now.Add(-time.Minute)
	out, err := f.call(t, f.HandleRequestEncounter, player, smallRoom)
	if err != nil || code(out) != "RATE_LIMITED" || f.store.records[stale].Status != StatusExpired || f.state(player).Streak != (score.Streak{}) || len(f.store.records) != 1 {
		t.Errorf("abandon à la limite horaire : %v, %v, rencontre %s, état %+v", out, err, f.store.records[stale].Status, f.state(player))
	}
}

// laggingStore simule une autre demande du même joueur, validée pendant que celle-ci
// attendait le verrou du joueur : la première lecture ne voit aucune rencontre en cours,
// la seconde voit celle que l'autre a créée.
type laggingStore struct {
	*memoryStore
	other Record
	once  *sync.Once
}

func (l laggingStore) Tx(ctx context.Context, fn func(tx Tx) error) error {
	err := l.memoryStore.Tx(ctx, func(tx Tx) error { return fn(laggingTx{tx, l}) })
	// L'autre demande est validée : l'annulation de celle-ci ne l'efface pas.
	l.mu.Lock()
	defer l.mu.Unlock()
	if _, kept := l.records[l.other.ID]; !kept {
		other := l.other
		l.records[other.ID] = &other
	}
	return err
}

type laggingTx struct {
	Tx
	l laggingStore
}

func (t laggingTx) Issued(userID string, lock bool) (Record, bool, error) {
	record, found, err := t.Tx.Issued(userID, lock)
	t.l.once.Do(func() {
		other := t.l.other
		t.l.records[other.ID] = &other
	})
	return record, found, err
}

func TestRequestSeesTheEncounterIssuedWhileItWaited(t *testing.T) {
	f := newFixture(t)
	other := Record{
		ID: "7c9e6679-7425-40de-944b-e07fc1f90ae7", UserID: player, Seed: 7, Wave: 1, Status: StatusIssued,
		IssuedAt: f.now, ExpiresAt: f.now.Add(time.Hour), Composition: Composition{Robots: []spawn.Robot{{RobotID: 1, Type: "SCOUT"}}, Pickups: []spawn.Pickup{}},
	}
	f.Store = laggingStore{f.store, other, &sync.Once{}}
	if id, _ := f.request(t, player); id != other.ID || len(f.store.records) != 1 {
		t.Errorf("rencontre %s, %d ligne(s) ; attendu celle de l'autre demande, redélivrée", id, len(f.store.records))
	}
	// Si celle de l'autre demande est déjà échue, la transaction repart du début pour la
	// verrouiller avant le joueur, et l'abandon est réglé normalement.
	f = newFixture(t)
	other.IssuedAt, other.ExpiresAt = f.now.Add(-2*time.Hour), f.now.Add(-time.Hour)
	f.Store = laggingStore{f.store, other, &sync.Once{}}
	if id, _ := f.request(t, player); id == other.ID || f.store.records[other.ID].Status != StatusExpired || len(f.store.records) != 2 {
		t.Errorf("rencontre %s, autre %s ; attendu une nouvelle rencontre et l'ancienne expirée", id, f.store.records[other.ID].Status)
	}
}

// rpc_get_profile lit player_state, créé au premier appel avec sa copie dans le stockage.
func TestLoadStateCreatesThePlayerOnce(t *testing.T) {
	f := newFixture(t)
	for range 2 {
		state, err := f.LoadState(context.Background(), player)
		if err != nil || !reflect.DeepEqual(*state, profile.State{UserID: player}) {
			t.Fatalf("état %+v, %v", state, err)
		}
	}
	if _, copied := f.mirror.objects[player]; !copied || f.store.commits != 2 || len(f.store.pending) != 0 || f.boards.writes != 0 {
		t.Errorf("copie %v, file %v, écritures de classement %d", f.mirror.objects, f.store.pending, f.boards.writes)
	}
	f.store.fail["Player"] = errBoom
	if _, err := f.LoadState(context.Background(), otherUser); err == nil {
		t.Error("base en panne : attendu une erreur")
	}
}
