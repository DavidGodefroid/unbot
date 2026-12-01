package profile

import (
	"context"
	"encoding/json"
	"errors"
	"strings"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/score"
)

// Un contexte annulé arrête les reprises : la première tentative part, pas la suivante.
func TestUpdateStopsRetryingWhenTheContextEnds(t *testing.T) {
	store := &fakeStore{objects: trusted(`{"xp":100}`), writeErr: ErrConflict}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	if _, err := newService(store).Update(ctx, "u1", func(*Stored) error { return nil }); !errors.Is(err, context.Canceled) || store.writes != 1 {
		t.Errorf("contexte annulé : %v après %d écriture(s)", err, store.writes)
	}
}

// Le marqueur des rencontres réglées est borné, et la liste d'origine n'est jamais modifiée.
func TestSettledEncountersAreBounded(t *testing.T) {
	var p Stored
	for i := range MaxSettled + 3 {
		before := p.Settled
		p.Settle(strings.Repeat("e", i+1), json.RawMessage(`{"n":1}`))
		if len(before) > 0 && before[len(before)-1].EncounterID != strings.Repeat("e", i) {
			t.Fatalf("liste précédente modifiée : %+v", before)
		}
	}
	if _, kept := p.Settlement("eee"); len(p.Settled) != MaxSettled || kept {
		t.Errorf("%d règlements gardés, les plus anciens compris : %+v", len(p.Settled), p.Settled)
	}
	if s, found := p.Settlement(strings.Repeat("e", MaxSettled+3)); !found || string(s.Result) != `{"n":1}` {
		t.Errorf("dernier règlement : %+v, %v", s, found)
	}
	p.Streak, p.LoanedWeapons = score.Streak{Kills: 3, Score: 40, Groups: 1}, []string{"SNIPER_RIFLE"}
	if p.EndStreak(); p.Streak != (score.Streak{}) || p.LoanedWeapons != nil || len(p.Settled) != MaxSettled {
		t.Errorf("fin de série : %+v", p)
	}
}
