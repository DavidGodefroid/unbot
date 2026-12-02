package leaderboard

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// fakeBoard pagine un classement en mémoire ; le curseur est le rang de départ.
type fakeBoard struct {
	scores map[string][]Entry
	fail   error
	limits []int
}

func (f *fakeBoard) Page(_ context.Context, kind, cursor, userID string, limit int) ([]Entry, *Entry, string, error) {
	f.limits = append(f.limits, limit)
	if f.fail != nil {
		return nil, nil, "", f.fail
	}
	start := 0
	if _, err := fmt.Sscan(cursor, &start); cursor != "" && err != nil {
		return nil, nil, "", ErrInvalidCursor
	}
	all := f.scores[kind]
	var own *Entry
	for i := range all {
		if all[i].UserID == userID {
			own = &all[i]
		}
	}
	end, next := min(start+limit, len(all)), ""
	if end < len(all) {
		next = fmt.Sprint(end)
	}
	return all[start:end], own, next, nil
}

func call(t *testing.T, board *fakeBoard, userID, payload string) string {
	t.Helper()
	body, err := rpc.Call(context.Background(), (&Service{Board: board}).HandleGetLeaderboard, userID, payload)
	if err != nil {
		t.Fatalf("panne interne : %v", err)
	}
	return body
}

func TestGetLeaderboardNominal(t *testing.T) {
	// L'exemple de docs/rpc.md.
	board := &fakeBoard{scores: map[string][]Entry{Weekly: {
		{Rank: 1, UserID: "u1", DisplayName: "Pseudo", Score: 9120},
		{Rank: 2, UserID: "moi", DisplayName: "Moi", Score: 1310},
	}}}
	want := `{"api_version":"1.0","kind":"WEEKLY","entries":[{"rank":1,"user_id":"u1","display_name":"Pseudo","score":9120},` +
		`{"rank":2,"user_id":"moi","display_name":"Moi","score":1310}],"own":{"rank":2,"user_id":"moi","display_name":"Moi","score":1310},"next_cursor":""}`
	if got := call(t, board, "moi", `{"kind":"WEEKLY","cursor":"","inconnu":1}`); got != want {
		t.Errorf("corps %s\nattendu %s", got, want)
	}
	// Classement vide, joueur non classé : tableau vide, pas de champ « own ».
	if got := call(t, board, "moi", `{"kind":"BEST_STREAK"}`); got != `{"api_version":"1.0","kind":"BEST_STREAK","entries":[],"next_cursor":""}` {
		t.Errorf("classement vide : %s", got)
	}
}

// Pages de 50 : 120 joueurs se lisent en trois pages, chaînées par next_cursor.
func TestGetLeaderboardPagesOfFifty(t *testing.T) {
	board := &fakeBoard{scores: map[string][]Entry{}}
	for i := range 120 {
		board.scores[BestStreak] = append(board.scores[BestStreak], Entry{Rank: int64(i + 1), UserID: fmt.Sprint("u", i+1), Score: int64(1000 - i)})
	}
	cursor, seen := "", 0
	for page, want := range []int{50, 50, 20} {
		body := call(t, board, "u120", fmt.Sprintf(`{"kind":"BEST_STREAK","cursor":%q}`, cursor))
		if got := strings.Count(body, `"rank":`) - 1; got != want || !strings.Contains(body, `"own":{"rank":120,"user_id":"u120"`) {
			t.Fatalf("page %d : %d entrées, attendu %d ; corps %s", page+1, got, want, body)
		}
		seen += want
		_, after, _ := strings.Cut(body, `"next_cursor":"`)
		cursor = strings.TrimSuffix(after, `"}`)
	}
	if seen != 120 || cursor != "" || fmt.Sprint(board.limits) != "[50 50 50]" {
		t.Errorf("%d entrées lues, dernier curseur %q, limites demandées %v", seen, cursor, board.limits)
	}
}

func TestGetLeaderboardErrors(t *testing.T) {
	board := &fakeBoard{}
	invalid := []string{``, `{}`, `{"kind":"DAILY"}`, `{"kind":"weekly"}`, `{"kind":7}`, `{"KIND":"WEEKLY"}`,
		`{"kind":"WEEKLY","cursor":5}`, `{"kind":"WEEKLY","cursor":"pas-un-curseur"}`}
	for _, payload := range invalid {
		if got := call(t, board, "moi", payload); !strings.HasPrefix(got, `{"error":{"code":"INVALID_ARGUMENT"`) {
			t.Errorf("entrée %s : %s, attendu INVALID_ARGUMENT", payload, got)
		}
	}
	if got := call(t, board, "", `{"kind":"WEEKLY"}`); !strings.Contains(got, `"UNAUTHENTICATED"`) {
		t.Errorf("sans session : %s", got)
	}
	if got := call(t, board, "moi", `{"kind":"WEEKLY","api_version":"2.0"}`); !strings.Contains(got, `"VERSION_MISMATCH"`) {
		t.Errorf("autre majeur : %s", got)
	}
	board.fail = errors.New("panne")
	if body, err := rpc.Call(context.Background(), (&Service{Board: board}).HandleGetLeaderboard, "moi", `{"kind":"WEEKLY"}`); err == nil || body != "" {
		t.Errorf("classement en panne : %q, %v ; attendu une panne interne", body, err)
	}
}
