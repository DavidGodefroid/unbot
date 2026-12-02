package module

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"slices"
	"strconv"
	"strings"
	"testing"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/leaderboard"
)

// fakeBoard imite un classement Nakama : opérateurs « incr », « best » et « set », ordre
// décroissant, curseur opaque (ici le rang de départ).
type fakeBoard struct {
	operator, cron string
	authoritative  bool
	ranks          bool
	scores         map[string]int64
}

func (f *fakeNakama) LeaderboardCreate(_ context.Context, id string, authoritative bool, sortOrder, operator, resetSchedule string, _ map[string]any, enableRanks bool) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.failBoards != nil {
		return f.failBoards
	}
	if sortOrder != "desc" || !slices.Contains([]string{"best", "set", "incr", "decr"}, operator) {
		return errors.New("expects sort order to be 'asc' or 'desc' and a known operator")
	}
	if f.boards == nil {
		f.boards = map[string]*fakeBoard{}
	}
	if _, exists := f.boards[id]; !exists { // Nakama ne modifie pas un classement existant
		f.boards[id] = &fakeBoard{operator: operator, cron: resetSchedule, authoritative: authoritative, ranks: enableRanks, scores: map[string]int64{}}
	}
	return nil
}

// LeaderboardRecordWrite applique l'opérateur du classement, ou celui de override s'il
// est donné (api.Operator), comme Nakama 3.42.0 (server/core_leaderboard.go).
func (f *fakeNakama) LeaderboardRecordWrite(_ context.Context, id, ownerID, _ string, score, _ int64, _ map[string]any, override *int) (*api.LeaderboardRecord, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	board := f.boards[id]
	switch {
	case f.failBoards != nil:
		return nil, f.failBoards
	case board == nil:
		return nil, runtime.ErrLeaderboardNotFound
	}
	operator := board.operator
	if override != nil {
		operator = map[api.Operator]string{api.Operator_BEST: "best", api.Operator_SET: "set", api.Operator_INCREMENT: "incr"}[api.Operator(*override)] //nolint:gosec // énumération
	}
	switch operator {
	case "incr":
		board.scores[ownerID] += score
	case "set":
		board.scores[ownerID] = score
	default:
		board.scores[ownerID] = max(board.scores[ownerID], score)
	}
	return &api.LeaderboardRecord{OwnerId: ownerID, Score: board.scores[ownerID]}, nil
}

func (f *fakeNakama) LeaderboardRecordDelete(_ context.Context, id, ownerID string) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if board := f.boards[id]; board != nil {
		delete(board.scores, ownerID)
	}
	return f.failBoards
}

func (f *fakeNakama) LeaderboardRecordsList(_ context.Context, id string, ownerIDs []string, limit int, cursor string, _ int64) (records, ownerRecords []*api.LeaderboardRecord, next, prev string, err error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	board := f.boards[id]
	if f.failBoards != nil || board == nil {
		return nil, nil, "", "", cmp.Or(f.failBoards, runtime.ErrLeaderboardNotFound)
	}
	start, err := strconv.Atoi(cmp.Or(cursor, "0"))
	if err != nil {
		return nil, nil, "", "", errors.New("leaderboard cursor invalid")
	}
	var all []*api.LeaderboardRecord
	for owner, score := range board.scores {
		all = append(all, &api.LeaderboardRecord{OwnerId: owner, Score: score})
	}
	slices.SortFunc(all, func(a, b *api.LeaderboardRecord) int {
		return cmp.Or(cmp.Compare(b.Score, a.Score), cmp.Compare(b.OwnerId, a.OwnerId))
	})
	for i, record := range all {
		record.Rank = int64(i + 1)
		if slices.Contains(ownerIDs, record.OwnerId) {
			ownerRecords = append(ownerRecords, record)
		}
	}
	end := min(start+limit, len(all))
	if end < len(all) {
		next = strconv.Itoa(end)
	}
	return all[start:end], ownerRecords, next, "", nil
}

// UsersGetId rend un compte par identifiant : pseudonyme « Pseudo de <id> » pour les
// identifiants de f.named, nom d'utilisateur seul pour les autres.
func (f *fakeNakama) UsersGetId(_ context.Context, userIDs, _ []string) ([]*api.User, error) { //nolint:revive // nom imposé par Nakama
	var users []*api.User
	for _, id := range userIDs {
		user := &api.User{Id: id, Username: "joueur-" + id}
		if slices.Contains(f.named, id) {
			user.DisplayName = "Pseudo de " + id
		}
		users = append(users, user)
	}
	return users, f.failWith
}

func TestCreateLeaderboards(t *testing.T) {
	nk := &fakeNakama{}
	for range 2 { // au second démarrage, les classements existent déjà
		if err := createLeaderboards(context.Background(), nk, "0 0 * * 1"); err != nil {
			t.Fatal(err)
		}
	}
	weekly, best := nk.boards["weekly"], nk.boards["best_streak"]
	if len(nk.boards) != 2 || weekly.operator != "set" || weekly.cron != "0 0 * * 1" || !weekly.authoritative || !weekly.ranks ||
		best.operator != "set" || best.cron != "" || !best.authoritative || !best.ranks {
		t.Errorf("classements créés : %+v, %+v", weekly, best)
	}
	nk.failBoards = errors.New("refus")
	if err := createLeaderboards(context.Background(), nk, "0 0 * * 1"); err == nil || !strings.Contains(err.Error(), "weekly") {
		t.Errorf("création refusée : %v", err)
	}
}

func TestBoardsWriteAndPage(t *testing.T) {
	ctx := context.Background()
	nk := &fakeNakama{named: []string{"b"}}
	// Un classement « weekly » créé avant ce lot avec l'opérateur « incr » : Nakama ne le
	// modifie pas, l'écriture impose « set » quand même.
	if err := nk.LeaderboardCreate(ctx, weeklyBoard, true, boardSortOrder, "incr", "0 0 * * 1", nil, true); err != nil {
		t.Fatal(err)
	}
	if err := createLeaderboards(ctx, nk, "0 0 * * 1"); err != nil || nk.boards["weekly"].operator != "incr" {
		t.Fatal(err)
	}
	b := boards{nk}
	// Projection : chaque écriture remplace le score, écrire deux fois ne double rien, un
	// score plus bas remplace un plus haut, un score nul retire la ligne.
	for _, write := range [][3]any{
		{leaderboard.Weekly, "a", 41}, {leaderboard.Weekly, "a", 41}, {leaderboard.Weekly, "a", 71}, {leaderboard.BestStreak, "a", 60},
		{leaderboard.BestStreak, "a", 51}, {leaderboard.Weekly, "b", 100}, {leaderboard.BestStreak, "b", 300},
		{leaderboard.Weekly, "c", 5}, {leaderboard.Weekly, "c", 0}, {leaderboard.BestStreak, "c", 0},
	} {
		if err := b.Write(ctx, write[0].(string), write[1].(string), int64(write[2].(int))); err != nil {
			t.Fatal(err)
		}
	}
	if w, s := nk.boards["weekly"].scores, nk.boards["best_streak"].scores; w["a"] != 71 || s["a"] != 51 || w["b"] != 100 || len(w) != 2 || len(s) != 2 {
		t.Errorf("scores hebdomadaires %v, meilleures séries %v", w, s)
	}
	if err := b.Write(ctx, "DAILY", "a", 1); err == nil {
		t.Error("classement inconnu accepté")
	}
	entries, own, next, err := b.Page(ctx, leaderboard.Weekly, "", "a", 50)
	want := "[{1 b Pseudo de b 100} {2 a joueur-a 71}]"
	if err != nil || fmt.Sprint(entries) != want || own == nil || *own != entries[1] || next != "" {
		t.Errorf("page %v, own %v, curseur %q, %v ; attendu %s", entries, own, next, err, want)
	}
	// Pagination, joueur non classé, curseur invalide.
	entries, own, next, err = b.Page(ctx, leaderboard.BestStreak, "", "c", 1)
	if err != nil || len(entries) != 1 || entries[0].UserID != "b" || own != nil || next != "1" {
		t.Errorf("première page de 1 : %v, own %v, curseur %q, %v", entries, own, next, err)
	}
	if entries, _, next, err = b.Page(ctx, leaderboard.BestStreak, next, "c", 1); err != nil || entries[0].UserID != "a" || entries[0].Rank != 2 || next != "" {
		t.Errorf("seconde page : %v, curseur %q, %v", entries, next, err)
	}
	if _, _, _, err := b.Page(ctx, leaderboard.Weekly, "n'importe quoi", "a", 50); !errors.Is(err, leaderboard.ErrInvalidCursor) {
		t.Errorf("curseur invalide : %v", err)
	}
	// Retrait d'un joueur exclu : plus aucune ligne, et le refaire ne change rien.
	for range 2 {
		for _, kind := range []string{leaderboard.Weekly, leaderboard.BestStreak} {
			if err := b.Write(ctx, kind, "a", 0); err != nil {
				t.Fatal(err)
			}
		}
	}
	if len(nk.boards["weekly"].scores) != 1 || len(nk.boards["best_streak"].scores) != 1 {
		t.Errorf("retrait : %v", nk.boards["weekly"].scores)
	}
	// Pannes : comptes, puis classements.
	nk.failWith = errors.New("panne des comptes")
	if _, _, _, err := b.Page(ctx, leaderboard.Weekly, "", "a", 50); err == nil || !strings.Contains(err.Error(), "pseudonymes") {
		t.Errorf("comptes en panne : %v", err)
	}
	nk.failBoards = errors.New("panne des classements")
	if _, _, _, err := b.Page(ctx, leaderboard.Weekly, "", "a", 50); err == nil || errors.Is(err, leaderboard.ErrInvalidCursor) {
		t.Errorf("classements en panne : %v", err)
	}
	if b.Write(ctx, leaderboard.Weekly, "a", 1) == nil || b.Write(ctx, leaderboard.Weekly, "a", 0) == nil {
		t.Error("pannes d'écriture avalées")
	}
}
