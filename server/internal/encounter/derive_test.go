package encounter

import (
	"context"
	"errors"
	"fmt"
	"reflect"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

func TestWeekStartIsMondayMidnightUTC(t *testing.T) {
	monday := time.Date(2026, 11, 30, 0, 0, 0, 0, time.UTC)
	paris := time.FixedZone("CET", 3600)
	for at, want := range map[time.Time]time.Time{
		monday:                         monday,
		monday.Add(-time.Nanosecond):   monday.AddDate(0, 0, -7),
		monday.Add(7*24*time.Hour - 1): monday,
		fixtureStart:                   monday, // mardi
		time.Date(2026, 12, 6, 23, 59, 59, 0, time.UTC): monday, // dimanche
		time.Date(2026, 12, 7, 0, 30, 0, 0, paris):      monday, // lundi à Paris, encore dimanche en UTC
	} {
		if got := WeekStart(at); !got.Equal(want) || got.Location() != time.UTC {
			t.Errorf("semaine de %v : %v, attendu %v", at, got, want)
		}
	}
}

// Le règlement ne suit pas la connexion du client : un contexte déjà annulé (Nakama
// l'annule quand le client coupe) n'empêche ni la transaction ni les projections.
func TestSettlingIgnoresClientCancellation(t *testing.T) {
	f := newFixture(t)
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	requested, err := f.HandleRequestEncounter(ctx, player, []byte(smallRoom))
	if err != nil {
		t.Fatal(err)
	}
	id := requested.(Issued).EncounterID
	f.now = f.now.Add(time.Minute)
	if _, err := f.HandleCompleteEncounter(ctx, player, []byte(f.fight(id))); err != nil {
		t.Fatal(err)
	}
	state := f.state(player)
	if f.store.records[id].Status != StatusCompleted || state.XP == 0 || f.boards.weekly[player] != state.XP || f.mirror.objects[player].XP != state.XP {
		t.Errorf("rencontre %s, état %+v, classement %v", f.store.records[id].Status, state, f.boards.weekly)
	}
}

// Arrêt entre la validation et l'écriture des classements : la file garde les projections,
// le rattrapage écrit la valeur exacte, et la refaire ne double rien.
func TestProjectionsAreCaughtUpExactly(t *testing.T) {
	f := newFixture(t)
	f.boards.fail, f.mirror.fail = errBoom, errBoom
	total := int64(0)
	for range 3 {
		out := f.complete(t, player, summaryJSON(f.issue(player), ""))
		if code(out) != "" {
			t.Fatalf("complétion pendant la panne des classements : %v", out)
		}
		points, _ := out["points"].(interface{ Int64() (int64, error) }).Int64()
		total += points
	}
	// Tout ce qui fait foi est validé ; rien n'est projeté, tout est dans la file.
	state := f.state(player)
	if state.XP != total || len(f.boards.weekly) != 0 || len(f.mirror.objects) != 0 || len(f.warnings) != 3 ||
		!reflect.DeepEqual(f.store.pendingKinds(player), []string{KindBestStreak, KindProfile, KindWeekly}) {
		t.Fatalf("pendant la panne : état %+v, classements %v, file %v, avertissements %q", state, f.boards.weekly, f.store.pending, f.warnings)
	}
	// Une projection qui vient d'échouer n'est pas reprise tout de suite : elle est due
	// 15 s plus tard, puis 30 s après l'échec suivant.
	if done, err := f.Drain(context.Background()); err != nil || done != 0 || len(f.store.pending) != 9 {
		t.Fatalf("rattrapage avant l'échéance : %d joueur(s), %v, file %v", done, err, f.store.pending)
	}
	f.now = f.now.Add(15 * time.Second)
	if done, err := f.Drain(context.Background()); err == nil || done != 0 || len(f.store.pending) != 9 {
		t.Fatalf("rattrapage pendant la panne : %d joueur(s), %v, file %v", done, err, f.store.pending)
	}
	// Une seule des deux écritures hors base revient : la file reste entière.
	f.boards.fail = nil
	f.now = f.now.Add(29 * time.Second)
	if done, err := f.Drain(context.Background()); err != nil || done != 0 {
		t.Fatalf("rattrapage une seconde avant la deuxième échéance : %d joueur(s), %v", done, err)
	}
	f.now = f.now.Add(time.Second)
	if _, err := f.Drain(context.Background()); err == nil || len(f.store.pending) != 9 {
		t.Fatalf("rattrapage à moitié : %v, file %v", err, f.store.pending)
	}
	f.mirror.fail = nil
	f.now = f.now.Add(time.Minute)
	for round := range 3 { // le rattrapage, puis deux passes de plus : même résultat
		if round > 0 {
			f.store.pending = append(f.store.pending, pendingRow{userID: player, kind: KindWeekly}, pendingRow{userID: player, kind: KindBestStreak}, pendingRow{userID: player, kind: KindProfile})
		}
		done, err := f.Drain(context.Background())
		if err != nil || done != 1 || len(f.store.pending) != 0 || f.boards.weekly[player] != total || f.boards.best[player] != state.BestStreak ||
			!reflect.DeepEqual(f.mirror.objects[player], state) {
			t.Fatalf("passe n° %d : %d joueur(s), %v, classements %v / %v, copie %+v ; attendu %d points", round, done, err, f.boards.weekly, f.boards.best, f.mirror.objects[player], total)
		}
	}
	if done, err := f.Drain(context.Background()); err != nil || done != 0 {
		t.Errorf("file vide : %d joueur(s), %v", done, err)
	}
}

// Rattrapage à cheval sur lundi 00:00 UTC : le score écrit est celui de la semaine en
// cours à l'instant de l'écriture, jamais celui de la semaine où la rencontre a été jouée.
func TestLateProjectionNeverCreditsTheWrongWeek(t *testing.T) {
	f := newFixture(t)
	f.now = time.Date(2026, 12, 6, 23, 50, 0, 0, time.UTC) // dimanche soir
	f.boards.fail = errBoom
	f.complete(t, player, summaryJSON(f.issue(player), "")) // 38 points, dimanche
	f.boards.fail = nil
	f.now = time.Date(2026, 12, 7, 0, 0, 5, 0, time.UTC) // lundi
	if _, err := f.Drain(context.Background()); err != nil || len(f.boards.weekly) != 0 || f.boards.best[player] != 38 || len(f.store.pending) != 0 {
		t.Fatalf("rattrapage le lundi d'une rencontre du dimanche : %v, semaine %v, meilleure série %v", err, f.boards.weekly, f.boards.best)
	}
	// La rencontre du lundi compte seule dans la nouvelle semaine.
	out := f.complete(t, player, summaryJSON(f.issue(player), ""))
	if f.boards.weekly[player] != 45 || show(out["points"]) != "45" || f.state(player).XP != 83 {
		t.Errorf("semaine après la rencontre du lundi : %v (réponse %v)", f.boards.weekly, out)
	}
	// La semaine change pendant l'écriture : la projection est refaite pour la nouvelle
	// semaine, où ces points n'ont rien à faire.
	f.now = time.Date(2026, 12, 13, 23, 59, 59, 0, time.UTC)
	f.store.pending = append(f.store.pending, pendingRow{userID: player, kind: KindWeekly})
	f.boards.beforeWrite = func() { f.now = time.Date(2026, 12, 14, 0, 0, 1, 0, time.UTC) }
	if err := f.Project(context.Background(), player); err != nil || len(f.boards.weekly) != 0 || f.boards.writes < 2 {
		t.Errorf("changement de semaine pendant l'écriture : %v, semaine %v", err, f.boards.weekly)
	}
}

// Un compte exclu n'est pas réinscrit par une projection concurrente : les applications
// d'un même joueur passent l'une après l'autre et relisent chacune l'état courant.
func TestExcludedAccountIsNotRelistedByAConcurrentProjection(t *testing.T) {
	f := newFixture(t)
	f.complete(t, player, summaryJSON(f.issue(player), ""))
	for range 2 {
		f.complete(t, player, forged(f.issue(player)))
	}
	if f.boards.weekly[player] != 38 || f.state(player).ExcludedFromLeaderboards {
		t.Fatalf("avant l'exclusion : %v", f.boards.weekly)
	}
	// Une projection du classement est en cours (elle a lu « pas exclu ») quand le
	// troisième rejet exclut le compte.
	f.store.pending = append(f.store.pending, pendingRow{userID: player, kind: KindWeekly})
	third := f.issue(player)
	var excluding sync.WaitGroup
	var once sync.Once
	f.boards.beforeWrite = func() {
		once.Do(func() {
			excluding.Go(func() { _, _ = rpc.Call(context.Background(), f.HandleCompleteEncounter, player, forged(third)) })
			for !f.state(player).ExcludedFromLeaderboards { // l'exclusion est validée avant que l'écriture ne parte
				time.Sleep(time.Millisecond)
			}
		})
	}
	if err := f.Project(context.Background(), player); err != nil {
		t.Fatal(err)
	}
	excluding.Wait()
	if len(f.boards.weekly) != 0 || len(f.boards.best) != 0 || len(f.store.pending) != 0 || !f.mirror.objects[player].ExcludedFromLeaderboards {
		t.Errorf("après l'exclusion : classements %v / %v, file %v", f.boards.weekly, f.boards.best, f.store.pending)
	}
	// Une rencontre honnête de l'exclu ne le réinscrit pas non plus.
	if out := f.complete(t, player, summaryJSON(f.issue(player), "")); code(out) != "" || len(f.boards.weekly) != 0 || len(f.boards.best) != 0 {
		t.Errorf("rencontre honnête d'un exclu : %v, classements %v", out, f.boards.weekly)
	}
}

func TestProjectFailuresKeepTheQueue(t *testing.T) {
	f := newFixture(t)
	f.store.players[player] = &profile.State{UserID: player, BestStreak: 70, Streak: score.Streak{Kills: 1}}
	f.store.pending = []pendingRow{{userID: player, kind: KindBestStreak}, {userID: otherUser, kind: KindProfile}}
	for _, method := range []string{"Claim", "Snapshot"} {
		f.store.fail[method] = errBoom
		if err := f.Project(context.Background(), player); !errors.Is(err, errBoom) || len(f.store.pending) != 2 || !strings.Contains(err.Error(), player) {
			t.Errorf("panne de %s : %v, file %v", method, err, f.store.pending)
		}
		delete(f.store.fail, method)
	}
	f.store.fail["PendingUsers"] = errBoom
	if _, err := f.Drain(context.Background()); !errors.Is(err, errBoom) {
		t.Errorf("file illisible : %v", err)
	}
	delete(f.store.fail, "PendingUsers")
	f.now = f.now.Add(15 * time.Second) // l'échéance de la ligne réclamée avant la panne de lecture
	// Un joueur sans état n'a rien à projeter : sa ligne est retirée, l'autre est appliquée.
	if done, err := f.Drain(context.Background()); err != nil || done != 2 || len(f.store.pending) != 0 || f.boards.best[player] != 70 || len(f.mirror.objects) != 0 {
		t.Errorf("rattrapage : %d joueur(s), %v, meilleure série %v, copies %v", done, err, f.boards.best, f.mirror.objects)
	}
	// Contexte terminé alors que toutes les places de projection sont prises.
	f.slots = make(chan struct{}, 1)
	f.slots <- struct{}{}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	if err := f.Project(ctx, player); !errors.Is(err, context.Canceled) {
		t.Errorf("places prises et contexte terminé : %v", err)
	}
}

// gateMirror retient l'écriture de la copie du profil des joueurs de held jusqu'à la
// fermeture de open (ou la fin du contexte), comme une ligne de stockage verrouillée.
type gateMirror struct {
	*fakeMirror
	mu       sync.Mutex
	held     map[string]bool
	open     chan struct{}
	waiting  int
	mostHeld int // depuis la dernière remise à zéro
}

func (g *gateMirror) WriteProfile(ctx context.Context, state *profile.State) error {
	g.mu.Lock()
	held := g.held[state.UserID]
	if held {
		g.waiting++
		g.mostHeld = max(g.mostHeld, g.waiting)
	}
	g.mu.Unlock()
	if held {
		defer func() { g.mu.Lock(); g.waiting--; g.mu.Unlock() }()
		select {
		case <-g.open:
		case <-ctx.Done():
			return ctx.Err()
		}
	}
	return g.fakeMirror.WriteProfile(ctx, state)
}

func (g *gateMirror) counts() (waiting, most int) {
	g.mu.Lock()
	defer g.mu.Unlock()
	return g.waiting, g.mostHeld
}

// Ordre de service du rattrapage. Des joueurs dont l'écriture est retenue (échec lent)
// ne retardent pas ceux dont la projection n'a jamais échoué :
//
//   - jamais tentés, plus anciens : les plus récents passent devant ;
//   - déjà en échec : au plus failedWorkers à la fois, et un joueur noté pendant la passe
//     est servi par le travailleur resté libre, sans attendre la fin des autres ;
//   - jamais tentés, plus récents (rafale) : les plus anciens passent quand même.
func TestDrainServesNeverFailedPlayersFirst(t *testing.T) {
	f := newFixture(t)
	gate := &gateMirror{fakeMirror: f.mirror, held: map[string]bool{}, open: make(chan struct{})}
	f.Mirror = gate
	id := func(group string, i int) string { return fmt.Sprintf("00000000-0000-4000-8000-%s%010d", group, i) }
	enqueue := func(userID string, attempts int) {
		f.store.mu.Lock()
		defer f.store.mu.Unlock()
		f.store.players[userID] = &profile.State{UserID: userID, XP: 1}
		f.store.pending = append(f.store.pending, pendingRow{userID: userID, kind: KindProfile, attempts: attempts, next: f.now.Add(-time.Minute)})
	}
	applied := func(userIDs ...string) bool {
		f.mirror.mu.Lock()
		defer f.mirror.mu.Unlock()
		for _, userID := range userIDs {
			if _, ok := f.mirror.objects[userID]; !ok {
				return false
			}
		}
		return true
	}
	within := func(d time.Duration, cond func() bool) bool {
		for end := time.Now().Add(d); time.Now().Before(end); time.Sleep(5 * time.Millisecond) {
			if cond() {
				return true
			}
		}
		return cond()
	}
	drain := func() <-chan int {
		out := make(chan int, 1)
		go func() {
			done, err := f.Drain(context.Background())
			if err != nil {
				t.Errorf("rattrapage : %v", err)
			}
			out <- done
		}()
		return out
	}

	// 1. Six joueurs jamais tentés, plus anciens, retenus ; deux joueurs plus récents.
	for i := range 6 {
		gate.held[id("a1", i)] = true
		enqueue(id("a1", i), 0)
	}
	enqueue(id("a2", 0), 0)
	enqueue(id("a2", 1), 0)
	result := drain()
	if !within(time.Second, func() bool { return applied(id("a2", 0), id("a2", 1)) }) {
		t.Fatal("les deux joueurs récents ne sont pas servis pendant que les anciens sont retenus")
	}
	close(gate.open)
	if done := <-result; done != 8 || len(f.store.pending) != 0 {
		t.Fatalf("première passe : %d joueur(s) appliqué(s), file %v", done, f.store.pending)
	}

	// 2. Huit joueurs déjà en échec, retenus. Pendant qu'ils occupent les travailleurs,
	// un joueur qui n'a jamais échoué est noté : il est servi tout de suite.
	gate.open, gate.mostHeld = make(chan struct{}), 0
	for i := range 8 {
		gate.held[id("b1", i)] = true
		enqueue(id("b1", i), 2)
	}
	result = drain()
	if !within(time.Second, func() bool { waiting, _ := gate.counts(); return waiting == failedWorkers }) {
		t.Fatal("les joueurs en échec n'occupent pas leurs travailleurs")
	}
	time.Sleep(3 * drainPoll)
	start := time.Now()
	enqueue(id("b2", 0), 0)
	if !within(time.Second, func() bool { return applied(id("b2", 0)) }) {
		t.Fatal("joueur noté pendant la passe : pas servi pendant que les joueurs en échec sont retenus")
	}
	t.Logf("joueur noté pendant la passe servi en %v", time.Since(start).Round(time.Millisecond))
	if _, most := gate.counts(); most != failedWorkers {
		t.Errorf("%d joueurs en échec servis à la fois, attendu %d", most, failedWorkers)
	}
	close(gate.open)
	if done := <-result; done != 9 || len(f.store.pending) != 0 {
		t.Fatalf("seconde passe : %d joueur(s) appliqué(s), file %v", done, f.store.pending)
	}

	// 3. Sens inverse : deux joueurs jamais tentés, puis une rafale de huit joueurs jamais
	// tentés, plus récents, retenus. Les deux sont servis par le travailleur des plus
	// anciens pendant que la rafale occupe les autres.
	gate.open = make(chan struct{})
	enqueue(id("c1", 0), 0)
	enqueue(id("c1", 1), 0)
	for i := range 8 {
		gate.held[id("c2", i)] = true
		enqueue(id("c2", i), 0)
	}
	result = drain()
	if !within(time.Second, func() bool { return applied(id("c1", 0), id("c1", 1)) }) {
		t.Fatal("les deux joueurs anciens ne sont pas servis pendant que la rafale plus récente est retenue")
	}
	close(gate.open)
	if done := <-result; done != 10 || len(f.store.pending) != 0 {
		t.Fatalf("troisième passe : %d joueur(s) appliqué(s), file %v", done, f.store.pending)
	}
}
