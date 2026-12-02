//go:build integration

package cell

import (
	"context"
	"database/sql"
	"fmt"
	"os"
	"strings"
	"sync"
	"testing"
	"time"

	_ "github.com/jackc/pgx/v5/stdlib" // pilote « pgx », celui de Nakama

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/itest"
	"github.com/davidgodefroid/unbot/server/internal/threat"
)

// db est ouverte par TestMain sur un PostgreSQL en conteneur, migrations appliquées.
var db *sql.DB

func TestMain(m *testing.M) {
	if !itest.Enabled() {
		fmt.Println("SAUTÉ : tests d'intégration de cell_state (UNBOT_INTEGRATION=1 pour les lancer)")
		return
	}
	os.Exit(run(m))
}

func run(m *testing.M) int {
	pg, err := itest.StartPostgres("cell")
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	defer pg.Stop()
	// Deux fois : la seconde passe ne doit rien rejouer.
	for _, want := range []string{"4 appliquée(s), 0 déjà en place", "0 appliquée(s), 4 déjà en place"} {
		out, err := pg.ApplyMigrations()
		if err != nil || !strings.Contains(out, want) {
			fmt.Fprintf(os.Stderr, "migrations : %q, %v ; attendu %q\n", out, err, want)
			return 1
		}
	}
	if db, err = sql.Open("pgx", pg.HostDSN); err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	defer func() { _ = db.Close() }()
	return m.Run()
}

func TestSQLStoreEnsureKeepsFirstValue(t *testing.T) {
	ctx, store := context.Background(), SQLStore{DB: db}
	period := time.Date(2026, 12, 1, 12, 0, 0, 0, time.UTC)
	if kills, err := store.Kills(ctx, "ensure", period); kills != 0 || err != nil {
		t.Fatalf("Kills sans ligne : %d, %v", kills, err)
	}
	for _, proposed := range []int{3, 5, 1} {
		if level, err := store.Ensure(ctx, "ensure", period, proposed); level != 3 || err != nil {
			t.Fatalf("Ensure(%d) : %d, %v ; attendu 3, la première valeur", proposed, level, err)
		}
	}
	// Une ligne existante n'est pas réécrite : son identifiant de version (xmin) ne bouge pas.
	var xminBefore, xminAfter string
	_ = db.QueryRowContext(ctx, `SELECT xmin::text FROM cell_state WHERE cell = 'ensure'`).Scan(&xminBefore)
	if _, err := store.Ensure(ctx, "ensure", period, 4); err != nil {
		t.Fatal(err)
	}
	_ = db.QueryRowContext(ctx, `SELECT xmin::text FROM cell_state WHERE cell = 'ensure'`).Scan(&xminAfter)
	if xminBefore == "" || xminBefore != xminAfter {
		t.Errorf("ligne réécrite par Ensure : xmin %q puis %q", xminBefore, xminAfter)
	}
	if level, err := store.Ensure(ctx, "ensure", period.Add(30*time.Minute), 5); level != 5 || err != nil {
		t.Errorf("autre période : %d, %v", level, err)
	}
	if _, err := store.Ensure(ctx, "ensure-hors-bornes", period, 6); err == nil {
		t.Error("menace 6 acceptée malgré la contrainte CHECK")
	}
}

func TestSQLStoreConcurrentEnsureAgrees(t *testing.T) {
	ctx, store := context.Background(), SQLStore{DB: db}
	period := time.Date(2026, 12, 1, 13, 0, 0, 0, time.UTC)
	levels := make([]int, 40)
	var wg sync.WaitGroup
	for i := range levels {
		wg.Go(func() {
			level, err := store.Ensure(ctx, "concurrent", period, 1+i%5) // chacun propose sa valeur
			if err != nil {
				t.Error(err)
			}
			levels[i] = level
		})
	}
	wg.Wait()
	for _, level := range levels {
		if level != levels[0] || level < 1 || level > 5 {
			t.Fatalf("appels simultanés en désaccord : %v", levels)
		}
	}
	var rows int
	if err := db.QueryRowContext(ctx, `SELECT count(*) FROM cell_state WHERE cell = 'concurrent'`).Scan(&rows); err != nil || rows != 1 {
		t.Errorf("%d ligne(s) pour la cellule, attendu 1 (%v)", rows, err)
	}
}

func TestSQLStoreKillsAndPurge(t *testing.T) {
	ctx, store := context.Background(), SQLStore{DB: db}
	period := time.Date(2026, 11, 1, 0, 0, 0, 0, time.UTC)
	if err := store.AddKills(ctx, "kills", period, 1); err == nil {
		t.Error("AddKills sans ligne : aucune erreur")
	}
	for _, start := range []time.Time{period, period.Add(30 * time.Minute)} {
		if _, err := store.Ensure(ctx, "kills", start, 2); err != nil {
			t.Fatal(err)
		}
	}
	var wg sync.WaitGroup
	for range 17 {
		wg.Go(func() {
			if err := store.AddKills(ctx, "kills", period, 3); err != nil {
				t.Error(err)
			}
		})
	}
	wg.Wait()
	if kills, err := store.Kills(ctx, "kills", period); kills != 51 || err != nil {
		t.Errorf("kills_in_period = %d (%v), attendu 51", kills, err)
	}
	// Strictement avant la limite : la ligne de 00:30 reste.
	purged, err := store.PurgeBefore(ctx, period.Add(30*time.Minute))
	if purged != 1 || err != nil {
		t.Errorf("purge : %d ligne(s), %v ; attendu 1", purged, err)
	}
	if level, err := store.Ensure(ctx, "kills", period.Add(30*time.Minute), 4); level != 2 || err != nil {
		t.Errorf("ligne de 00:30 après purge : menace %d (%v), attendu 2 conservé", level, err)
	}
}

// Le service entier sur la vraie table : bonus à 51 kills, pas à 50, et purge à une heure
// (ADR 0013).
func TestServiceOnPostgres(t *testing.T) {
	ctx := context.Background()
	now := time.Date(2026, 12, 1, 15, 10, 0, 0, time.UTC)
	loaded, err := balance.Load("../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	s := &Service{Store: SQLStore{DB: db}, Now: func() time.Time { return now }, Config: ConfigFrom(loaded, testSalt)}
	cells := map[string]int{"891f1d48a37ffff": 50, "891f1d48a33ffff": 51}
	for cell, kills := range cells {
		if err := s.RecordKills(ctx, cell, kills, now); err != nil {
			t.Fatal(err)
		}
	}
	now = now.Add(30 * time.Minute)
	for cell, kills := range cells {
		want := threat.Base(testSalt, cell, threat.PeriodStart(now, 30*time.Minute), 1, 5)
		if kills > 50 {
			want = min(want+1, 5)
		}
		level, end, err := s.Threat(ctx, cell)
		if err != nil || level != want || !end.Equal(time.Date(2026, 12, 1, 16, 0, 0, 0, time.UTC)) {
			t.Errorf("%s après %d kills : menace %d, fin %s (%v) ; attendu %d", cell, kills, level, end, err, want)
		}
	}
	now = time.Date(2026, 12, 1, 16, 20, 0, 0, time.UTC) // une heure et 20 minutes après le début de la période de 15:00
	if purged, err := s.Purge(ctx); err != nil || purged < 2 {
		t.Fatalf("purge : %d ligne(s), %v", purged, err)
	}
	var left int
	err = db.QueryRowContext(ctx, `SELECT count(*) FROM cell_state WHERE cell LIKE '891f1d48a3%'`).Scan(&left)
	if err != nil || left != 2 {
		t.Errorf("%d ligne(s) restantes (%v), attendu les 2 de la période de 15:30", left, err)
	}
}
