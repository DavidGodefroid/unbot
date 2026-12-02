package encounter

import (
	"cmp"
	"context"
	"errors"
	"maps"
	"slices"
	"sync"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/cell"
	"github.com/davidgodefroid/unbot/server/internal/profile"
)

// memoryStore garde les tables en mémoire, avec les mêmes règles que SQLStore. Une seule
// transaction à la fois : la plus stricte des isolations, sans attente de verrou à simuler.
type memoryStore struct {
	mu          sync.Mutex
	records     map[string]*Record
	completedAt map[string]time.Time // colonne completed_at
	cellKills   map[string]int       // colonne cell_kills_applied
	players     map[string]*profile.State
	flags       []flag
	pending     []pendingRow   // derived_pending
	kills       map[string]int // cell_state.kills_in_period, par cellule
	// fail casse une opération, par nom : « Tx » (ouverture), « Commit », ou une méthode.
	fail map[string]error
	// commits compte les transactions validées.
	commits  int
	deriveMu sync.Mutex
}

// flag est une ligne de plausibility_flags.
type flag struct {
	userID, rule, detail string
	at                   time.Time
}

// pendingRow est une ligne de derived_pending.
type pendingRow struct{ userID, kind string }

func newMemoryStore() *memoryStore {
	return &memoryStore{
		records: map[string]*Record{}, completedAt: map[string]time.Time{}, cellKills: map[string]int{},
		players: map[string]*profile.State{}, kills: map[string]int{}, fail: map[string]error{},
	}
}

// snapshot copie tout ce qu'une transaction peut écrire.
func (m *memoryStore) snapshot() *memoryStore {
	copied := &memoryStore{
		records: map[string]*Record{}, completedAt: maps.Clone(m.completedAt), cellKills: maps.Clone(m.cellKills),
		players: map[string]*profile.State{}, flags: slices.Clone(m.flags), pending: slices.Clone(m.pending), kills: maps.Clone(m.kills),
	}
	for id, record := range m.records {
		r := *record
		copied.records[id] = &r
	}
	for id, state := range m.players {
		copied.players[id] = cloneState(state)
	}
	return copied
}

func cloneState(state *profile.State) *profile.State {
	copied := *state
	copied.LoanedWeapons = slices.Clone(state.LoanedWeapons)
	return &copied
}

func (m *memoryStore) Tx(ctx context.Context, fn func(tx Tx) error) error {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := cmp.Or(ctx.Err(), m.fail["Tx"]); err != nil {
		return err
	}
	before := m.snapshot()
	err := fn(memoryTx{m})
	if err == nil {
		err = m.fail["Commit"]
	}
	if err != nil { // ROLLBACK
		m.records, m.completedAt, m.cellKills, m.players = before.records, before.completedAt, before.cellKills, before.players
		m.flags, m.pending, m.kills = before.flags, before.pending, before.kills
		return err
	}
	m.commits++
	return nil
}

type memoryTx struct{ m *memoryStore }

func (t memoryTx) Encounter(id string) (Record, bool, error) {
	record, found := t.m.records[id]
	if !found || t.m.fail["Encounter"] != nil {
		return Record{}, false, t.m.fail["Encounter"]
	}
	return *record, true, nil
}

func (t memoryTx) Issued(userID string, _ bool) (Record, bool, error) {
	if err := t.m.fail["Issued"]; err != nil {
		return Record{}, false, err
	}
	for _, id := range slices.Sorted(maps.Keys(t.m.records)) {
		if record := t.m.records[id]; record.UserID == userID && record.Status == StatusIssued {
			return *record, true, nil
		}
	}
	return Record{}, false, nil
}

func (t memoryTx) Player(userID string) (*profile.State, bool, error) {
	if err := t.m.fail["Player"]; err != nil {
		return nil, false, err
	}
	state, found := t.m.players[userID]
	if !found {
		state = &profile.State{UserID: userID}
		t.m.players[userID] = state
	}
	state.UserID = userID
	return cloneState(state), !found, nil
}

func (t memoryTx) SavePlayer(state *profile.State) error {
	if err := t.m.fail["SavePlayer"]; err != nil {
		return err
	}
	t.m.players[state.UserID] = cloneState(state)
	return nil
}

func (t memoryTx) IssuedSince(userID string, since time.Time) (int, error) {
	count := 0
	for _, record := range t.m.records {
		if record.UserID == userID && record.IssuedAt.After(since) {
			count++
		}
	}
	return count, t.m.fail["IssuedSince"]
}

func (t memoryTx) Insert(record Record) error {
	if err := t.m.fail["Insert"]; err != nil {
		return err
	}
	if _, open, _ := t.Issued(record.UserID, false); open {
		return errors.New("index unique encounters_one_issued_per_user")
	}
	t.m.records[record.ID] = &record
	return nil
}

func (t memoryTx) Close(id, status string, result []byte, at time.Time, cellKills int) error {
	record := t.m.records[id]
	switch {
	case t.m.fail["Close"] != nil:
		return t.m.fail["Close"]
	case record == nil || record.Status != StatusIssued:
		return errors.New("0 ligne mise à jour, attendu 1")
	}
	record.Status = status
	if status == StatusCompleted {
		record.Result, t.m.completedAt[id] = result, at
		if cellKills > 0 {
			t.m.cellKills[id] = cellKills
		}
	}
	return nil
}

func (t memoryTx) Flag(userID, rule string, detail []byte, at, since time.Time) (int, error) {
	if err := t.m.fail["Flag"]; err != nil {
		return 0, err
	}
	t.m.flags = append(t.m.flags, flag{userID, rule, string(detail), at})
	failures := 0
	for _, existing := range t.m.flags {
		if existing.userID == userID && existing.at.After(since) {
			failures++
		}
	}
	return failures, nil
}

func (t memoryTx) Enqueue(userID string, kinds ...string) error {
	for _, kind := range kinds {
		t.m.pending = append(t.m.pending, pendingRow{userID, kind})
	}
	return t.m.fail["Enqueue"]
}

func (t memoryTx) Cells() cell.Store { return memoryCells(t) }

// memoryCells est cell_state vu d'une transaction : seuls les kills comptent ici.
type memoryCells struct{ m *memoryStore }

func (c memoryCells) Kills(context.Context, string, time.Time) (int, error) { return 0, nil }
func (c memoryCells) Ensure(_ context.Context, _ string, _ time.Time, threatLevel int) (int, error) {
	return threatLevel, nil
}

func (c memoryCells) AddKills(_ context.Context, cellID string, _ time.Time, kills int) error {
	c.m.kills[cellID] += kills
	return c.m.fail["AddKills"]
}
func (c memoryCells) PurgeBefore(context.Context, time.Time) (int64, error) { return 0, nil }

func (m *memoryStore) Overdue(_ context.Context, now time.Time, limit int) ([]string, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var overdue []*Record
	for _, record := range m.records {
		if m.fail["Overdue"] == nil && record.Status == StatusIssued && record.ExpiresAt.Before(now) {
			overdue = append(overdue, record)
		}
	}
	slices.SortFunc(overdue, func(a, b *Record) int { return cmp.Or(a.ExpiresAt.Compare(b.ExpiresAt), cmp.Compare(a.ID, b.ID)) })
	ids := make([]string, 0, len(overdue))
	for _, record := range overdue[:min(limit, len(overdue))] {
		ids = append(ids, record.ID)
	}
	return ids, m.fail["Overdue"]
}

func (m *memoryStore) ClearCells(_ context.Context, issuedBefore time.Time) (int64, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var count int64
	for _, record := range m.records {
		if m.fail["ClearCells"] == nil && record.Cell != "" && record.IssuedAt.Before(issuedBefore) {
			record.Cell, record.Composition = "", Composition{}
			count++
		}
	}
	return count, m.fail["ClearCells"]
}

func (m *memoryStore) PendingUsers(_ context.Context, limit int) ([]string, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var users []string
	for _, row := range m.pending {
		if !slices.Contains(users, row.userID) {
			users = append(users, row.userID)
		}
	}
	return users[:min(limit, len(users))], m.fail["PendingUsers"]
}

// pendingKinds rend les projections en attente du joueur, triées et sans doublon.
func (m *memoryStore) pendingKinds(userID string) []string {
	var kinds []string
	for _, row := range m.pending {
		if row.userID == userID {
			kinds = append(kinds, row.kind)
		}
	}
	slices.Sort(kinds)
	return slices.Compact(kinds)
}

// Derive implémente Store comme SQLStore : une application à la fois, les lignes retirées
// d'abord et remises si fn échoue, les lectures faites sur l'état courant.
func (m *memoryStore) Derive(ctx context.Context, userID string, fn func(d Derivation) error) error {
	m.deriveMu.Lock()
	defer m.deriveMu.Unlock()
	m.mu.Lock()
	if err := cmp.Or(ctx.Err(), m.fail["Derive"]); err != nil {
		m.mu.Unlock()
		return err
	}
	kinds := m.pendingKinds(userID)
	taken := slices.DeleteFunc(slices.Clone(m.pending), func(row pendingRow) bool { return row.userID != userID })
	m.pending = slices.DeleteFunc(m.pending, func(row pendingRow) bool { return row.userID == userID })
	m.mu.Unlock()
	if len(kinds) == 0 {
		return nil
	}
	err := fn(memoryDerivation{m, userID, kinds})
	if err != nil {
		m.mu.Lock()
		m.pending = append(taken, m.pending...)
		m.mu.Unlock()
	}
	return err
}

type memoryDerivation struct {
	m      *memoryStore
	userID string
	kinds  []string
}

func (d memoryDerivation) Kinds() []string { return d.kinds }

func (d memoryDerivation) Read(weekStart time.Time) (*profile.State, int64, error) {
	d.m.mu.Lock()
	defer d.m.mu.Unlock()
	if err := d.m.fail["Read"]; err != nil {
		return nil, 0, err
	}
	var weekly int64
	for id, record := range d.m.records {
		if record.UserID == d.userID && record.Status == StatusCompleted && !d.m.completedAt[id].Before(weekStart) {
			weekly += decodeOutcome(record.Result).Output.Points
		}
	}
	state, found := d.m.players[d.userID]
	if !found {
		return nil, weekly, nil
	}
	return cloneState(state), weekly, nil
}
