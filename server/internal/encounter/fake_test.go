package encounter

import (
	"cmp"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"math/rand/v2"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/cell"
	"github.com/davidgodefroid/unbot/server/internal/leaderboard"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/progression"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

const (
	player     = "0b0f7a3e-5a51-4c2b-9d0e-2f6f3c1a9e77"
	otherUser  = "7c9e6679-7425-40de-944b-e07fc1f90ae7"
	sampleCell = "891f1d48a37ffff" // cellule d'exemple de docs/rpc.md
)

var errBoom = errors.New("panne")

// decodeOutcome lit la colonne result d'une rencontre terminée.
func decodeOutcome(result []byte) outcome {
	var decoded outcome
	_ = json.Unmarshal(result, &decoded)
	return decoded
}

// fakeCells rend une menace fixe ; les kills vont dans le stockage de la transaction.
type fakeCells struct {
	mu     sync.Mutex
	threat int
	asked  []string
	fail   error
}

func (f *fakeCells) Threat(ctx context.Context, cellID string) (int, time.Time, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	if err := ctx.Err(); err != nil {
		return 0, time.Time{}, err
	}
	f.asked = append(f.asked, cellID)
	if cellID != sampleCell {
		return 0, time.Time{}, rpc.Errorf(rpc.InvalidArgument, "cell invalide")
	}
	return f.threat, time.Time{}, f.fail
}

// ThreatAt rend la menace qu'avait la cellule à l'instant demandé : 3 au départ de
// l'horloge des tests, puis un de plus par demi-heure, quelle que soit la menace courante.
func (f *fakeCells) ThreatAt(_ context.Context, _ string, at time.Time) (int, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	return 3 + int(at.Sub(fixtureStart)/(30*time.Minute)), f.fail
}

func (f *fakeCells) RecordKillsIn(ctx context.Context, store cell.Store, cellID string, kills int, _ time.Time) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.fail != nil {
		return f.fail
	}
	return store.AddKills(ctx, cellID, time.Time{}, kills)
}

// fakeBoards tient les classements. fail casse les écritures ; beforeWrite est appelé
// juste avant chacune.
type fakeBoards struct {
	mu          sync.Mutex
	weekly      map[string]int64
	best        map[string]int64
	writes      int
	fail        error
	beforeWrite func()
}

func (f *fakeBoards) Write(ctx context.Context, kind, userID string, score int64) error {
	if f.beforeWrite != nil {
		f.beforeWrite()
	}
	f.mu.Lock()
	defer f.mu.Unlock()
	if err := cmp.Or(ctx.Err(), f.fail); err != nil {
		return err
	}
	f.writes++
	board := map[string]map[string]int64{leaderboard.Weekly: f.weekly, leaderboard.BestStreak: f.best}[kind]
	if board == nil {
		return fmt.Errorf("classement inconnu : %q", kind)
	}
	if delete(board, userID); score > 0 {
		board[userID] = score
	}
	return nil
}

// fakeMirror garde la dernière copie de chaque profil.
type fakeMirror struct {
	mu      sync.Mutex
	objects map[string]profile.State
	fail    error
}

func (f *fakeMirror) WriteProfile(ctx context.Context, state *profile.State) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if err := cmp.Or(ctx.Err(), f.fail); err != nil {
		return err
	}
	f.objects[state.UserID] = *cloneState(state)
	return nil
}

// fixtureStart est l'heure de départ de l'horloge des tests : un mardi.
var fixtureStart = time.Date(2026, 12, 1, 11, 0, 0, 0, time.UTC)

// fixture réunit un service et ses doublures. L'horloge avance à la main.
type fixture struct {
	*Service
	store    *memoryStore
	cells    *fakeCells
	boards   *fakeBoards
	mirror   *fakeMirror
	mu       sync.Mutex
	warnings []string
	now      time.Time
}

func newFixture(t *testing.T) *fixture {
	t.Helper()
	cfg, err := balance.Load("../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	unlocks := map[string]int{}
	for name, weapon := range cfg.Weapons.Weapons {
		unlocks[name] = weapon.UnlockLevel
	}
	table := progression.New(cfg.Progression.XPPerLevelFactor, cfg.Progression.MaxLevel, unlocks)
	f := &fixture{
		store:  newMemoryStore(),
		boards: &fakeBoards{weekly: map[string]int64{}, best: map[string]int64{}},
		mirror: &fakeMirror{objects: map[string]profile.State{}},
		cells:  &fakeCells{threat: 3},
		now:    fixtureStart,
	}
	f.store.now = func() time.Time { return f.now }
	f.Service = &Service{
		Store: f.store, Cells: f.cells, Boards: f.boards, Mirror: f.mirror, Balance: cfg, Table: table, Rules: score.NewRules(cfg),
		Now: func() time.Time { return f.now }, Entropy: rand.NewChaCha8([32]byte{1}),
		Warn: func(format string, args ...any) {
			f.mu.Lock()
			defer f.mu.Unlock()
			f.warnings = append(f.warnings, fmt.Sprintf(format, args...))
		},
	}
	return f
}

// state rend l'état du joueur, vide s'il n'en a pas.
func (f *fixture) state(userID string) profile.State {
	f.store.mu.Lock()
	defer f.store.mu.Unlock()
	if state, found := f.store.players[userID]; found {
		return *cloneState(state)
	}
	return profile.State{}
}

// call passe par l'enveloppe commune, comme Nakama, et décode le corps. internal reçoit
// l'erreur d'une panne interne.
func (f *fixture) call(t *testing.T, handler rpc.Handler, userID, payload string) (out map[string]any, internal error) {
	t.Helper()
	body, err := rpc.Call(context.Background(), handler, userID, payload)
	if err != nil {
		return nil, err
	}
	decoder := json.NewDecoder(strings.NewReader(body))
	decoder.UseNumber()
	if err := decoder.Decode(&out); err != nil {
		t.Fatalf("corps illisible %q : %v", body, err)
	}
	return out, nil
}

// code rend le code d'erreur du contrat porté par une réponse, "" si elle a réussi.
func code(out map[string]any) string {
	envelope, _ := out["error"].(map[string]any)
	value, _ := envelope["code"].(string)
	return value
}

const smallRoom = `{"cell":"` + sampleCell + `","playable_area_m2":12,"device_tier":"A"}`

// request demande une rencontre de petite surface et rend son identifiant et sa vague.
func (f *fixture) request(t *testing.T, userID string) (id, wave string) {
	t.Helper()
	out, err := f.call(t, f.HandleRequestEncounter, userID, smallRoom)
	if err != nil || code(out) != "" {
		t.Fatalf("rpc_request_encounter : %v, %v", out, err)
	}
	return out["encounter_id"].(string), show(out["wave"])
}

// fight rend un résumé honnête de la rencontre, au pistolet seul : tous les robots, le
// moins de balles possible (⌈vie ÷ 40⌉ chacun), tirées tous les tiers de seconde.
func (f *fixture) fight(id string) string {
	shots, kills := 0, []string{}
	f.store.mu.Lock()
	robots := f.store.records[id].Composition.Robots
	f.store.mu.Unlock()
	for _, robot := range robots {
		shots += (f.Balance.Robots.Robots[robot.Type].Health + 39) / 40
		kills = append(kills, fmt.Sprintf(`{"robot_id":%d,"weapon":"PISTOL","weak_point":true,"at_ms":0}`, robot.RobotID))
	}
	return fmt.Sprintf(`{"encounter_id":%q,"duration_ms":%d,"shots_fired":%d,"kills":[%s]}`, id, (shots-1)*1000/3, shots, strings.Join(kills, ","))
}

// show écrit des valeurs séparées par des espaces, quel que soit leur type.
func show(values ...any) string {
	parts := make([]string, len(values))
	for i, value := range values {
		parts[i] = fmt.Sprint(value)
	}
	return strings.Join(parts, " ")
}
