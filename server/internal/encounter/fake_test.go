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

// memoryProfiles garde un profil par joueur.
type memoryProfiles struct {
	mu       sync.Mutex
	profiles map[string]*profile.Stored
	table    *progression.Table
	// fail casse lectures et écritures, failUpdate les écritures seules.
	fail, failUpdate error
}

func (m *memoryProfiles) Load(_ context.Context, userID string) (*profile.Stored, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if m.fail != nil {
		return nil, m.fail
	}
	if _, found := m.profiles[userID]; !found {
		m.profiles[userID] = &profile.Stored{Level: 1}
	}
	copied := *m.profiles[userID]
	return &copied, nil
}

func (m *memoryProfiles) Update(_ context.Context, userID string, change func(*profile.Stored) error) (*profile.Stored, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := cmp.Or(m.fail, m.failUpdate); err != nil {
		return nil, err
	}
	stored := &profile.Stored{Level: 1}
	if existing, found := m.profiles[userID]; found {
		*stored = *existing
	}
	if err := change(stored); err != nil {
		return nil, err
	}
	stored.Level = m.table.Level(stored.XP)
	stored.UnlockedWeapons = m.table.UnlockedWeapons(stored.Level)
	m.profiles[userID] = stored
	copied := *stored
	return &copied, nil
}

// fakeCells rend une menace fixe et note les kills crédités.
type fakeCells struct {
	mu     sync.Mutex
	threat int
	asked  []string
	kills  map[string]int
	fail   error
}

func (f *fakeCells) Threat(_ context.Context, cell string) (int, time.Time, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.asked = append(f.asked, cell)
	if cell != sampleCell {
		return 0, time.Time{}, rpc.Errorf(rpc.InvalidArgument, "cell invalide")
	}
	return f.threat, time.Time{}, f.fail
}

func (f *fakeCells) RecordKills(_ context.Context, cell string, kills int, _ time.Time) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.fail != nil {
		return f.fail
	}
	f.kills[cell] += kills
	return nil
}

// fixture réunit un service et ses doublures. L'horloge avance à la main.
type fixture struct {
	*Service
	store    *memoryStore
	profiles *memoryProfiles
	cells    *fakeCells
	boards   *fakeBoards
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
		store:    &memoryStore{records: map[string]*Record{}, results: map[string][]byte{}, fail: map[string]error{}},
		boards:   &fakeBoards{weekly: map[string]int64{}, best: map[string]int64{}},
		profiles: &memoryProfiles{profiles: map[string]*profile.Stored{}, table: table},
		cells:    &fakeCells{threat: 3, kills: map[string]int{}},
		now:      time.Date(2026, 12, 1, 11, 0, 0, 0, time.UTC),
	}
	f.Service = &Service{
		Store: f.store, Profiles: f.profiles, Cells: f.cells, Boards: f.boards, Balance: cfg, Table: table, Rules: score.NewRules(cfg),
		Now: func() time.Time { return f.now }, Entropy: rand.NewChaCha8([32]byte{1}),
		Warn: func(format string, args ...any) { f.warnings = append(f.warnings, fmt.Sprintf(format, args...)) },
	}
	return f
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

// fakeBoards note ce qui est écrit dans les classements. fail casse les écritures,
// failRemove les retraits ; beforeSubmit est appelé juste avant chaque écriture.
type fakeBoards struct {
	mu               sync.Mutex
	weekly           map[string]int64
	best             map[string]int64
	removed          []string
	fail, failRemove error
	beforeSubmit     func()
}

func (f *fakeBoards) Submit(_ context.Context, userID string, weeklyPoints, bestStreak int64) error {
	if f.beforeSubmit != nil {
		f.beforeSubmit()
	}
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.fail != nil {
		return f.fail
	}
	f.weekly[userID] += weeklyPoints
	f.best[userID] = max(f.best[userID], bestStreak)
	return nil
}

func (f *fakeBoards) Remove(_ context.Context, userID string) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.failRemove != nil {
		return f.failRemove
	}
	f.removed = append(f.removed, userID)
	delete(f.weekly, userID)
	delete(f.best, userID)
	return nil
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
	for _, robot := range f.store.records[id].Composition.Robots {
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
