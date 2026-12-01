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

// memoryStore garde les rencontres en mémoire, avec les mêmes règles que SQLStore.
type memoryStore struct {
	mu      sync.Mutex
	records map[string]*Record
	results map[string][]byte
	flags   []flag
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
	f.kills[cell] += kills
	return f.fail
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

func (m *memoryStore) Get(_ context.Context, id string) (Record, bool, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	record, found := m.records[id]
	if !found || m.fail["Get"] != nil {
		return Record{}, false, m.fail["Get"]
	}
	return *record, true, nil
}

func (m *memoryStore) Close(_ context.Context, id, status string) (bool, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	record := m.records[id]
	if m.fail["Close"] != nil || record == nil || record.Status != StatusIssued {
		return false, m.fail["Close"]
	}
	record.Status = status
	return true, nil
}

func (m *memoryStore) Reopen(_ context.Context, id string) error {
	m.mu.Lock()
	defer m.mu.Unlock()
	if record := m.records[id]; m.fail["Reopen"] == nil && record.Status == StatusCompleted && m.results[id] == nil {
		record.Status = StatusIssued
	}
	return m.fail["Reopen"]
}

func (m *memoryStore) SetResult(_ context.Context, id string, result []byte) error {
	m.mu.Lock()
	defer m.mu.Unlock()
	if m.fail["SetResult"] == nil {
		m.results[id] = result
	}
	return m.fail["SetResult"]
}

func (m *memoryStore) Flag(_ context.Context, userID, rule string, detail []byte, at, since time.Time) (int, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := m.fail["Flag"]; err != nil {
		return 0, err
	}
	m.flags = append(m.flags, flag{userID, rule, string(detail), at})
	failures := 0
	for _, existing := range m.flags {
		if existing.userID == userID && existing.at.After(since) {
			failures++
		}
	}
	return failures, nil
}

// flag est une ligne de plausibility_flags.
type flag struct {
	userID, rule, detail string
	at                   time.Time
}

// fakeBoards note ce qui est écrit dans les classements.
type fakeBoards struct {
	mu      sync.Mutex
	weekly  map[string]int64
	best    map[string]int64
	removed []string
	fail    error
}

func (f *fakeBoards) Submit(_ context.Context, userID string, weeklyPoints, bestStreak int64) error {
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
	f.removed = append(f.removed, userID)
	delete(f.weekly, userID)
	delete(f.best, userID)
	return f.fail
}

// show écrit des valeurs séparées par des espaces, quel que soit leur type.
func show(values ...any) string {
	parts := make([]string, len(values))
	for i, value := range values {
		parts[i] = fmt.Sprint(value)
	}
	return strings.Join(parts, " ")
}
