package encounter

import (
	"context"
	"encoding/json"
	"errors"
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

// memoryStore garde les rencontres en mémoire, avec les mêmes règles que SQLStore.
type memoryStore struct {
	mu      sync.Mutex
	records map[string]*Record
	fail    map[string]error // par nom de méthode
}

func (m *memoryStore) Issue(_ context.Context, record Record, since time.Time, limit int) (bool, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := m.fail["Issue"]; err != nil {
		return false, err
	}
	count := 0
	for _, existing := range m.records {
		if existing.UserID == record.UserID && existing.IssuedAt.After(since) {
			count++
		}
	}
	if count >= limit {
		return false, nil
	}
	m.records[record.ID] = &record
	return true, nil
}

// memoryProfiles garde un profil par joueur.
type memoryProfiles struct {
	mu       sync.Mutex
	profiles map[string]*profile.Stored
	table    *progression.Table
	fail     error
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

func (m *memoryProfiles) Update(ctx context.Context, userID string, change func(*profile.Stored) error) (*profile.Stored, error) {
	stored, err := m.Load(ctx, userID)
	if err != nil {
		return nil, err
	}
	m.mu.Lock()
	defer m.mu.Unlock()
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
	f.kills[cell] += kills
	return f.fail
}

// fixture réunit un service et ses doublures. L'horloge avance à la main.
type fixture struct {
	*Service
	store    *memoryStore
	profiles *memoryProfiles
	cells    *fakeCells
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
		store:    &memoryStore{records: map[string]*Record{}, fail: map[string]error{}},
		profiles: &memoryProfiles{profiles: map[string]*profile.Stored{}, table: table},
		cells:    &fakeCells{threat: 3, kills: map[string]int{}},
		now:      time.Date(2026, 12, 1, 11, 0, 0, 0, time.UTC),
	}
	f.Service = &Service{
		Store: f.store, Profiles: f.profiles, Cells: f.cells, Balance: cfg, Table: table, Rules: score.NewRules(cfg),
		Now: func() time.Time { return f.now }, Entropy: rand.NewChaCha8([32]byte{1}),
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
