package encounter

import (
	"cmp"
	"context"
	"encoding/json"
	"slices"
	"sync"
	"time"
)

// memoryStore garde les rencontres en mémoire, avec les mêmes règles que SQLStore.
type memoryStore struct {
	mu      sync.Mutex
	records map[string]*Record
	results map[string][]byte
	flags   []flag
	fail    map[string]error // par nom de méthode
}

// flag est une ligne de plausibility_flags.
type flag struct {
	userID, rule, detail string
	at                   time.Time
}

func (m *memoryStore) Issue(_ context.Context, userID string, since time.Time, limit int, credited map[string][]byte,
	build func(abandoned bool) (Record, error),
) (bool, []string, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if err := m.fail["Issue"]; err != nil {
		return false, nil, err
	}
	count := 0
	var open []*Record
	for _, existing := range m.records {
		if existing.UserID != userID {
			continue
		}
		if existing.IssuedAt.After(since) {
			count++
		}
		if existing.Status == StatusIssued {
			open = append(open, existing)
		}
	}
	if count >= limit {
		return false, nil, nil
	}
	// Composer d'abord : une erreur de build n'écrit rien, comme la transaction SQL.
	abandoned := []string{}
	for _, existing := range open {
		if credited[existing.ID] == nil {
			abandoned = append(abandoned, existing.ID)
		}
	}
	record, err := build(len(abandoned) > 0)
	if err != nil {
		return false, nil, err
	}
	for _, existing := range open {
		if existing.Status = StatusExpired; credited[existing.ID] != nil {
			existing.Status, m.results[existing.ID] = StatusCompleted, credited[existing.ID]
		}
	}
	m.records[record.ID] = &record
	return true, abandoned, nil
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

func (m *memoryStore) Close(_ context.Context, id, status string, result []byte) (bool, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	record := m.records[id]
	if m.fail["Close"] != nil || record == nil {
		return false, m.fail["Close"]
	}
	if record.Status != StatusIssued && (record.Status != StatusExpired || status != StatusCompleted) {
		return false, nil
	}
	record.Status = status
	if delete(m.results, id); result != nil {
		m.results[id] = result
	}
	return true, nil
}

func (m *memoryStore) Reject(_ context.Context, ref Ref, rule string, detail []byte, at, since time.Time) (bool, int, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	record := m.records[ref.ID]
	if m.fail["Reject"] != nil || record == nil || record.Status != StatusIssued {
		return false, 0, m.fail["Reject"]
	}
	record.Status = StatusRejected
	m.flags = append(m.flags, flag{ref.UserID, rule, string(detail), at})
	failures := 0
	for _, existing := range m.flags {
		if existing.userID == ref.UserID && existing.at.After(since) {
			failures++
		}
	}
	return true, failures, nil
}

func (m *memoryStore) ExpireStale(_ context.Context, _, staleBefore time.Time) (int64, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var count int64
	for _, record := range m.records {
		if m.fail["ExpireStale"] == nil && record.Status == StatusIssued && record.ExpiresAt.Before(staleBefore) {
			record.Status = StatusExpired
			count++
		}
	}
	return count, m.fail["ExpireStale"]
}

func (m *memoryStore) Overdue(_ context.Context, now time.Time, limit int) ([]Ref, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var refs []Ref
	for _, record := range m.records {
		if m.fail["Overdue"] == nil && record.Status == StatusIssued && record.ExpiresAt.Before(now) {
			refs = append(refs, Ref{record.ID, record.UserID})
		}
	}
	slices.SortFunc(refs, func(a, b Ref) int { return cmp.Compare(a.ID, b.ID) })
	return refs[:min(limit, len(refs))], m.fail["Overdue"]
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

// marks lit les clés du résultat d'une rencontre.
func (m *memoryStore) marks(id string) map[string]any {
	var result map[string]any
	_ = json.Unmarshal(m.results[id], &result)
	return result
}

func (m *memoryStore) Pending(_ context.Context, userID string, limit int) ([]Derived, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var pending []Derived
	for id, record := range m.records {
		marks := m.marks(id)
		if record.Status == StatusCompleted && (marks[taskBoards] != nil || marks[taskCell] != nil) && (userID == "" || record.UserID == userID) {
			pending = append(pending, Derived{Ref: Ref{id, record.UserID}, Cell: record.Cell, IssuedAt: record.IssuedAt, Result: m.results[id]})
		}
	}
	slices.SortFunc(pending, func(a, b Derived) int { return cmp.Or(a.IssuedAt.Compare(b.IssuedAt), cmp.Compare(a.ID, b.ID)) })
	return pending[:min(limit, len(pending))], m.fail["Pending"]
}

func (m *memoryStore) Claim(_ context.Context, id, task string) (bool, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	marks := m.marks(id)
	if m.fail["Claim"] != nil || marks[task] == nil {
		return false, m.fail["Claim"]
	}
	delete(marks, task)
	m.results[id], _ = json.Marshal(marks)
	return true, nil
}

func (m *memoryStore) Restore(_ context.Context, id, task string) error {
	m.mu.Lock()
	defer m.mu.Unlock()
	if marks := m.marks(id); m.fail["Restore"] == nil && marks != nil {
		marks[task] = true
		m.results[id], _ = json.Marshal(marks)
	}
	return m.fail["Restore"]
}

func (m *memoryStore) Flagged(_ context.Context, since time.Time, failures int) ([]string, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	counts := map[string]int{}
	for _, existing := range m.flags {
		if existing.at.After(since) {
			counts[existing.userID]++
		}
	}
	var users []string
	for userID, count := range counts {
		if count >= failures {
			users = append(users, userID)
		}
	}
	slices.Sort(users)
	return users, m.fail["Flagged"]
}
