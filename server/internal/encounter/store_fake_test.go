package encounter

import (
	"cmp"
	"context"
	"encoding/json"
	"errors"
	"fmt"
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
	commits int
	// now est l'horloge de la file (now() de PostgreSQL pour SQLStore) ; lastID son compteur.
	now    func() time.Time
	lastID int64
	// gone liste les comptes supprimés (absents de la table users de Nakama).
	gone map[string]bool
}

// flag est une ligne de plausibility_flags.
type flag struct {
	userID, rule, detail string
	at                   time.Time
}

// pendingRow est une ligne de derived_pending. id est donné à la première réclamation ;
// next est l'instant à partir duquel la ligne est due (zéro : tout de suite).
type pendingRow struct {
	userID, kind string
	id           int64
	attempts     int
	next         time.Time
}

func newMemoryStore() *memoryStore {
	return &memoryStore{
		records: map[string]*Record{}, completedAt: map[string]time.Time{}, cellKills: map[string]int{},
		players: map[string]*profile.State{}, kills: map[string]int{}, fail: map[string]error{},
		now: time.Now, gone: map[string]bool{},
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

func (t memoryTx) Account(userID string) (bool, error) {
	if err := t.m.fail["Account"]; err != nil {
		return false, err
	}
	return !t.m.gone[userID], nil
}

func (t memoryTx) Encounter(id, ownerID string) (Record, bool, error) {
	record, found := t.m.records[id]
	if !found || t.m.fail["Encounter"] != nil || (ownerID != "" && record.UserID != ownerID) {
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
		return fmt.Errorf("%w : index unique encounters_one_issued_per_user", ErrOpenEncounter)
	}
	t.m.records[record.ID] = &record
	return nil
}

func (t memoryTx) InsertSquad(record Record, completedAt time.Time, cellKills int) (bool, error) {
	if err := t.m.fail["InsertSquad"]; err != nil {
		return false, err
	}
	if t.m.records[record.ID] != nil {
		return false, nil
	}
	t.m.records[record.ID], t.m.completedAt[record.ID] = &record, completedAt
	if cellKills > 0 {
		t.m.cellKills[record.ID] = cellKills
	}
	return true, nil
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
		t.m.pending = append(t.m.pending, pendingRow{userID: userID, kind: kind})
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

func (m *memoryStore) Overdue(_ context.Context, now time.Time, limit int) ([]OverdueEncounter, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var overdue []*Record
	for _, record := range m.records {
		if m.fail["Overdue"] == nil && record.Status == StatusIssued && record.ExpiresAt.Before(now) {
			overdue = append(overdue, record)
		}
	}
	slices.SortFunc(overdue, func(a, b *Record) int { return cmp.Or(a.ExpiresAt.Compare(b.ExpiresAt), cmp.Compare(a.ID, b.ID)) })
	ids := make([]OverdueEncounter, 0, len(overdue))
	for _, record := range overdue[:min(limit, len(overdue))] {
		ids = append(ids, OverdueEncounter{ID: record.ID, UserID: record.UserID})
	}
	return ids, m.fail["Overdue"]
}

func (m *memoryStore) ClearCells(_ context.Context, issuedBefore time.Time) (int64, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var count int64
	// Les kills de cell_state ne sont gardés ici que par cellule, sans période : seule
	// cell_kills_applied est effacée. Le test sur PostgreSQL couvre la remise à zéro.
	for id, record := range m.records {
		if _, applied := m.cellKills[id]; m.fail["ClearCells"] == nil && (record.Cell != "" || applied) && record.IssuedAt.Before(issuedBefore) {
			record.Cell, record.Composition = "", Composition{}
			delete(m.cellKills, id)
			count++
		}
	}
	return count, m.fail["ClearCells"]
}

// due dit si une ligne de la file peut être réclamée.
func (m *memoryStore) due(row pendingRow) bool { return !row.next.After(m.now()) }

// PendingUsers implémente Store comme SQLStore : jamais tentés d'abord, les plus
// récents en tête (position dans la file) ; puis ceux en échec, l'échéance la plus
// ancienne en tête. Avec oldest : jamais tentés seulement, les plus anciens en tête.
func (m *memoryStore) PendingUsers(_ context.Context, limit int, skip []string, oldest bool) ([]Pending, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	type user struct {
		Pending
		due            time.Time
		oldest, newest int
	}
	byID := map[string]*user{}
	var users []*user
	for i, row := range m.pending {
		u := byID[row.userID]
		if u == nil {
			u = &user{Pending: Pending{UserID: row.userID}, newest: -1}
			byID[row.userID] = u
		}
		u.Failed = u.Failed || row.attempts > 0
		if !m.due(row) || slices.Contains(skip, row.userID) {
			continue
		}
		if u.newest < 0 {
			users, u.due, u.oldest = append(users, u), row.next, i
		}
		u.newest, u.due = i, minTime(u.due, row.next)
	}
	if oldest {
		users = slices.DeleteFunc(users, func(u *user) bool { return u.Failed })
	}
	slices.SortStableFunc(users, func(a, b *user) int {
		switch {
		case oldest:
			return a.oldest - b.oldest
		case a.Failed != b.Failed:
			return map[bool]int{false: -1, true: 1}[a.Failed]
		case !a.Failed:
			return b.newest - a.newest
		default:
			return a.due.Compare(b.due)
		}
	})
	out := make([]Pending, 0, len(users))
	for _, u := range users[:min(limit, len(users))] {
		out = append(out, u.Pending)
	}
	return out, m.fail["PendingUsers"]
}

func minTime(a, b time.Time) time.Time {
	if b.Before(a) {
		return b
	}
	return a
}

// pendingKinds rend les projections en attente du joueur, dues ou non, triées et sans doublon.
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

// Claim implémente Store comme SQLStore : les lignes dues du joueur restent dans la file,
// repoussées de 15 s, 30 s, 1 min… jusqu'à 15 min.
func (m *memoryStore) Claim(ctx context.Context, userID string) (Claim, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := cmp.Or(ctx.Err(), m.fail["Claim"]); err != nil {
		return Claim{}, err
	}
	var claim Claim
	for i := range m.pending {
		row := &m.pending[i]
		if row.userID != userID || !m.due(*row) {
			continue
		}
		if row.id == 0 { // ligne posée par un test
			m.lastID++
			row.id = m.lastID
		}
		row.next = m.now().Add(min(15*time.Minute, 15*time.Second<<min(row.attempts, 6)))
		row.attempts++
		claim.IDs = append(claim.IDs, row.id)
		claim.Kinds = append(claim.Kinds, row.kind)
	}
	slices.Sort(claim.Kinds)
	claim.Kinds = slices.Compact(claim.Kinds)
	return claim, nil
}

func (m *memoryStore) Release(ctx context.Context, claim Claim) error {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := cmp.Or(ctx.Err(), m.fail["Release"]); err != nil {
		return err
	}
	m.pending = slices.DeleteFunc(m.pending, func(row pendingRow) bool { return row.id != 0 && slices.Contains(claim.IDs, row.id) })
	return nil
}

func (m *memoryStore) Snapshot(ctx context.Context, userID string, weekStart time.Time) (Snapshot, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := cmp.Or(ctx.Err(), m.fail["Snapshot"]); err != nil {
		return Snapshot{}, err
	}
	snapshot := Snapshot{AccountExists: !m.gone[userID]}
	for id, record := range m.records {
		if record.UserID == userID && record.Status == StatusCompleted && !m.completedAt[id].Before(weekStart) && record.DeviceTier != TierUnranked {
			snapshot.WeeklyPoints += decodeOutcome(record.Result).Output.Points
		}
	}
	if state, found := m.players[userID]; found {
		snapshot.State = cloneState(state)
	}
	return snapshot, nil
}

// owners rend les joueurs qui ont au moins une ligne dans une table du jeu.
func (m *memoryStore) owners() []string {
	owners := slices.Collect(maps.Keys(m.players))
	for _, record := range m.records {
		owners = append(owners, record.UserID)
	}
	for _, flagged := range m.flags {
		owners = append(owners, flagged.userID)
	}
	for _, row := range m.pending {
		owners = append(owners, row.userID)
	}
	slices.Sort(owners)
	return slices.DeleteFunc(slices.Compact(owners), func(userID string) bool { return userID == "" })
}

func (m *memoryStore) PurgePlayer(ctx context.Context, userID string) (int64, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := cmp.Or(ctx.Err(), m.fail["PurgePlayer"]); err != nil {
		return 0, err
	}
	before := len(m.records) + len(m.players) + len(m.flags) + len(m.pending)
	for id, record := range m.records {
		if record.UserID == userID {
			delete(m.records, id)
			delete(m.completedAt, id)
			delete(m.cellKills, id)
		}
	}
	delete(m.players, userID)
	m.flags = slices.DeleteFunc(m.flags, func(flagged flag) bool { return flagged.userID == userID })
	m.pending = slices.DeleteFunc(m.pending, func(row pendingRow) bool { return row.userID == userID })
	return int64(before - len(m.records) - len(m.players) - len(m.flags) - len(m.pending)), nil
}

func (m *memoryStore) AccountExists(ctx context.Context, userID string) (bool, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := cmp.Or(ctx.Err(), m.fail["AccountExists"]); err != nil {
		return false, err
	}
	return !m.gone[userID], nil
}

func (m *memoryStore) Orphans(_ context.Context, limit int) ([]string, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	orphans := slices.DeleteFunc(m.owners(), func(userID string) bool { return !m.gone[userID] })
	return orphans[:min(limit, len(orphans))], m.fail["Orphans"]
}

func (m *memoryStore) Export(ctx context.Context, userID string) (Export, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := cmp.Or(ctx.Err(), m.fail["Export"]); err != nil {
		return Export{}, err
	}
	data := Export{AccountExists: !m.gone[userID]}
	if !data.AccountExists {
		return Export{}, nil
	}
	if state, found := m.players[userID]; found {
		data.State = cloneState(state)
	}
	for _, id := range slices.Sorted(maps.Keys(m.records)) {
		record := m.records[id]
		if record.UserID != userID {
			continue
		}
		exported := ExportedEncounter{
			ID: id, MatchID: record.MatchID, IssuedAt: record.IssuedAt, ExpiresAt: record.ExpiresAt, Status: record.Status, Cell: record.Cell,
			Seed: int64(record.Seed), Wave: record.Wave, Result: record.Result, DeviceTier: record.DeviceTier, //nolint:gosec // graine inférieure à 2^63
		}
		if record.Composition.Robots != nil || record.Composition.Pickups != nil {
			exported.Composition, _ = json.Marshal(record.Composition)
		}
		if at, done := m.completedAt[id]; done {
			exported.CompletedAt = &at
		}
		if kills, applied := m.cellKills[id]; applied {
			n := int64(kills)
			exported.CellKillsApplied = &n
		}
		if record.Status == StatusCompleted {
			points := decodeOutcome(record.Result).Output.Points
			exported.Points = &points
		}
		data.Encounters = append(data.Encounters, exported)
	}
	slices.SortStableFunc(data.Encounters, func(a, b ExportedEncounter) int { return a.IssuedAt.Compare(b.IssuedAt) })
	for _, flagged := range m.flags {
		if flagged.userID == userID {
			data.Flags = append(data.Flags, ExportedFlag{Rule: flagged.rule, Detail: json.RawMessage(flagged.detail), CreatedAt: flagged.at})
		}
	}
	return data, nil
}
