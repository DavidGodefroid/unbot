package encounter

import (
	"context"
	"fmt"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

func (f *fixture) statuses(userID string) map[string]int {
	counts := map[string]int{}
	for _, record := range f.store.records {
		if record.UserID == userID {
			counts[record.Status]++
		}
	}
	return counts
}

// B4, scénario de la relecture : terminée, terminée, abandonnée, terminée… Une rencontre
// délivrée qui n'est pas complétée termine la série : « wave » et le multiplicateur
// repartent de 1 après chaque abandon, et le joueur n'a qu'une rencontre en cours.
func TestAbandonedEncounterEndsTheStreak(t *testing.T) {
	f := newFixture(t)
	f.profiles.profiles[player] = &profile.Stored{LoanedWeapons: []string{"SNIPER_RIFLE"}}
	play := func(wantWave string) map[string]any {
		t.Helper()
		id, wave := f.request(t, player)
		out := f.complete(t, player, f.fight(id))
		if wave != wantWave || code(out) != "" {
			t.Fatalf("vague %s (attendu %s), complétion %v", wave, wantWave, out)
		}
		return out
	}
	first, second := play("1"), play("2")
	if show(first["multiplier"]) == "1" || show(second["streak_score"]) == show(second["points"]) {
		t.Fatalf("la série ne monte pas : %v puis %v", first, second)
	}
	for round := range 3 {
		abandoned, wave := f.request(t, player)
		if wave != "3" && round == 0 {
			t.Fatalf("troisième groupe : vague %s", wave)
		}
		// La demande suivante abandonne la rencontre en cours : la série retombe à zéro
		// (score, robots, groupes détruits, arme prêtée), la nouvelle repart en vague 1.
		id, wave := f.request(t, player)
		stored := f.profiles.profiles[player]
		if wave != "1" || stored.Streak != (score.Streak{}) || len(stored.LoanedWeapons) != 0 || stored.BestStreak == 0 {
			t.Fatalf("tour %d, après un abandon : vague %s, profil %+v", round, wave, stored)
		}
		if f.store.records[abandoned].Status != StatusExpired || f.statuses(player)[StatusIssued] != 1 {
			t.Fatalf("tour %d : rencontre abandonnée %s, états %v", round, f.store.records[abandoned].Status, f.statuses(player))
		}
		// La rencontre abandonnée ne se complète plus, et ne crédite rien.
		xp := stored.XP
		if out := f.complete(t, player, f.fight(abandoned)); code(out) != "EXPIRED" || f.profiles.profiles[player].XP != xp {
			t.Fatalf("tour %d, complétion d'une rencontre abandonnée : %v", round, out)
		}
		// Le multiplicateur repart de 1 : les points de la série sont ceux de la rencontre.
		out := f.complete(t, player, f.fight(id))
		if code(out) != "" || show(out["streak_score"]) != show(out["points"]) {
			t.Fatalf("tour %d, première rencontre après un abandon : %v", round, out)
		}
		play("2")
	}
	// Une rencontre complétée n'abandonne rien : pas de remise à zéro à la demande suivante.
	if _, wave := f.request(t, player); wave != "3" || f.statuses(player)[StatusExpired] != 3 {
		t.Errorf("après deux rencontres terminées : vague %s, états %v", wave, f.statuses(player))
	}
	// Un autre joueur n'est pas touché.
	f.request(t, otherUser)
	f.request(t, player)
	if states := f.statuses(otherUser); states[StatusIssued] != 1 || len(states) != 1 {
		t.Errorf("rencontres d'un autre joueur : %v", states)
	}
}

// aliveProfiles refuse tout appel dont le contexte est annulé, comme le ferait Nakama.
type aliveProfiles struct{ Profiles }

func (a aliveProfiles) Load(ctx context.Context, userID string) (*profile.Stored, error) {
	if ctx.Err() != nil {
		return nil, ctx.Err()
	}
	return a.Profiles.Load(ctx, userID)
}

func (a aliveProfiles) Update(ctx context.Context, userID string, change func(*profile.Stored) error) (*profile.Stored, error) {
	if _, bounded := ctx.Deadline(); ctx.Err() != nil || !bounded {
		return nil, fmt.Errorf("contexte annulé ou sans délai : %w", ctx.Err())
	}
	return a.Profiles.Update(ctx, userID, change)
}

// B1 : une fois l'entrée validée, le travail ne suit plus l'annulation du client.
func TestSettlingIgnoresClientCancellation(t *testing.T) {
	f := newFixture(t)
	f.Profiles = aliveProfiles{f.profiles}
	gone, cancel := context.WithCancel(context.Background())
	cancel()
	first := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	body, err := rpc.Call(gone, f.HandleCompleteEncounter, player, summaryJSON(first, ""))
	if err != nil || !strings.Contains(body, `"points":38`) || f.store.records[first].Status != StatusCompleted || f.boards.weekly[player] != 38 {
		t.Fatalf("complétion d'un client parti : %s, %v, état %s", body, err, f.store.records[first].Status)
	}
	// Demande d'un client parti : la rencontre en cours est abandonnée et la série retombe,
	// l'un ne va pas sans l'autre.
	pending := f.issue(player)
	if _, err := rpc.Call(gone, f.HandleRequestEncounter, player, smallRoom); err != nil {
		t.Fatal(err)
	}
	if f.store.records[pending].Status != StatusExpired || f.profiles.profiles[player].Streak.Kills != 0 {
		t.Errorf("abandon d'un client parti : état %s, série %+v", f.store.records[pending].Status, f.profiles.profiles[player].Streak)
	}
	// Rejet d'un client parti : signalement, état et série.
	f.profiles.profiles[player].Streak.Kills = 4
	bad := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	if body, err := rpc.Call(gone, f.HandleCompleteEncounter, player, forged(bad)); err != nil || !strings.Contains(body, "IMPLAUSIBLE") ||
		f.store.records[bad].Status != StatusRejected || len(f.store.flags) != 1 || f.profiles.profiles[player].Streak.Kills != 0 {
		t.Errorf("rejet d'un client parti : %s, %v, état %s, signalements %d", body, err, f.store.records[bad].Status, len(f.store.flags))
	}
}

// B1 : la complétion est idempotente et sans perte. Le crédit du profil porte le marqueur
// de la rencontre ; un rejeu ne recrédite pas, finit la fermeture et rend la même sortie.
func TestCompletionIsIdempotentAndLossless(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	replay := func() (string, error) {
		return rpc.Call(context.Background(), f.HandleCompleteEncounter, player, summaryJSON(id, ""))
	}
	// Profil en panne : rien n'est écrit, la rencontre reste à terminer.
	f.profiles.failUpdate = errBoom
	if _, err := replay(); err == nil || f.store.records[id].Status != StatusIssued || f.profiles.profiles[player].XP != 0 {
		t.Fatalf("profil en panne : erreur %v, état %s", err, f.store.records[id].Status)
	}
	// Crédit écrit, fermeture en panne (ou appel interrompu là) : le crédit tient.
	f.profiles.failUpdate, f.store.fail["Close"] = nil, errBoom
	first, err := replay()
	stored := f.profiles.profiles[player]
	if err != nil || !strings.Contains(first, `"points":38`) || f.store.records[id].Status != StatusIssued || stored.XP != 38 ||
		len(stored.Settled) != 1 || len(f.warnings) != 1 || !strings.Contains(f.warnings[0], "fermeture en attente") {
		t.Fatalf("fermeture en panne : %s, %v, profil %+v, avertissements %q", first, err, stored, f.warnings)
	}
	// Rejeu, fermeture toujours en panne : panne interne, aucun second crédit.
	if _, err := replay(); err == nil || f.profiles.profiles[player].XP != 38 {
		t.Fatalf("rejeu avec fermeture en panne : %v, profil %+v", err, f.profiles.profiles[player])
	}
	// Rejeu : même sortie, pas de second crédit, fermeture et écritures dérivées faites.
	f.store.fail["Close"] = nil
	second, err := replay()
	stored = f.profiles.profiles[player]
	if err != nil || second != first || stored.XP != 38 || stored.TotalKills != 2 || stored.Streak.Kills != 2 ||
		f.store.records[id].Status != StatusCompleted || f.boards.weekly[player] != 38 || f.cells.kills[sampleCell] != 2 {
		t.Fatalf("rejeu : %s (premier appel %s), %v, profil %+v, classement %v", second, first, err, stored, f.boards.weekly)
	}
	// Rejeu d'une rencontre terminée : ALREADY_COMPLETED, comme le veut le contrat.
	if third, err := replay(); err != nil || !strings.Contains(third, "ALREADY_COMPLETED") || f.profiles.profiles[player].XP != 38 || f.boards.weekly[player] != 38 {
		t.Errorf("rejeu d'une rencontre terminée : %s, %v", third, err)
	}
	// Sans rejeu : la demande suivante finit de fermer la rencontre créditée au lieu de
	// l'abandonner, et la série continue.
	f.store.fail["Close"] = errBoom
	lost := f.issue(player)
	if out := f.complete(t, player, summaryJSON(lost, "")); code(out) != "" || f.store.records[lost].Status != StatusIssued {
		t.Fatalf("crédit sans fermeture : %v", out)
	}
	f.store.fail["Close"] = nil
	next, wave := f.request(t, player)
	if wave != "3" || f.store.records[lost].Status != StatusCompleted || !strings.Contains(string(f.store.results[lost]), `"points":`) ||
		f.profiles.profiles[player].Streak.Kills != 4 {
		t.Fatalf("demande après un crédit sans fermeture : vague %s, état %s, série %+v", wave, f.store.records[lost].Status, f.profiles.profiles[player].Streak)
	}
	// Ses écritures dérivées sont rattrapées à la complétion suivante.
	weekly := f.boards.weekly[player]
	out := f.complete(t, player, f.fight(next))
	points, _ := out["points"].(interface{ Int64() (int64, error) }).Int64()
	if f.boards.weekly[player] != f.profiles.profiles[player].XP || f.boards.weekly[player] <= weekly+points {
		t.Errorf("classement de la semaine %d, expérience %d", f.boards.weekly[player], f.profiles.profiles[player].XP)
	}
}

// Les écritures dérivées manquées sont rattrapées, jamais doublées.
func TestDerivedWritesAreCaughtUp(t *testing.T) {
	f := newFixture(t)
	f.boards.fail, f.cells.fail = errBoom, errBoom
	first := f.issue(player)
	if out := f.complete(t, player, summaryJSON(first, "")); code(out) != "" || f.profiles.profiles[player].XP != 38 || len(f.warnings) != 2 {
		t.Fatalf("écritures dérivées en panne : %v, avertissements %q", out, f.warnings)
	}
	if marks := f.store.marks(first); marks[taskBoards] != true || marks[taskCell] != true || len(f.boards.weekly) != 0 {
		t.Fatalf("marques après la panne : %v", marks)
	}
	// Classements revenus, cellule toujours en panne : la complétion suivante rattrape.
	f.boards.fail = nil
	second := f.issue(player)
	f.complete(t, player, summaryJSON(second, ""))
	xp := f.profiles.profiles[player].XP
	if f.boards.weekly[player] != xp || f.boards.best[player] != xp || f.store.marks(first)[taskBoards] != nil || f.store.marks(second)[taskCell] != true {
		t.Fatalf("classements rattrapés : %v / %v pour %d points, marques %v", f.boards.weekly, f.boards.best, xp, f.store.marks(first))
	}
	// Cellule revenue : la tâche de rétention rattrape, une seule fois.
	f.cells.fail = nil
	for range 2 {
		if _, _, err := f.Sweep(context.Background()); err != nil {
			t.Fatal(err)
		}
	}
	if f.cells.kills[sampleCell] != 4 || f.boards.weekly[player] != xp || len(f.store.marks(second)) == 0 || f.store.marks(second)[taskCell] != nil {
		t.Errorf("kills de cellule %v, classement %v, marques %v", f.cells.kills, f.boards.weekly, f.store.marks(second))
	}
	// Pannes du stockage pendant le rattrapage : journalisées, la complétion tient.
	for _, method := range []string{"Pending", "Claim", "Restore"} {
		f := newFixture(t)
		f.store.fail[method], f.boards.fail = errBoom, errBoom
		if out := f.complete(t, player, summaryJSON(f.issue(player), "")); code(out) != "" || len(f.warnings) == 0 {
			t.Errorf("panne de %s : %v, avertissements %q", method, out, f.warnings)
		}
	}
}

// conflictStore est un stockage de profils versionné, comme celui de Nakama : une écriture
// faite sur une version périmée est refusée. La pause entre lecture et écriture provoque
// les conflits.
type conflictStore struct {
	mu        sync.Mutex
	objects   map[string]profile.Object
	conflicts int
}

func (c *conflictStore) Read(_ context.Context, userID string) (profile.Object, bool, error) {
	c.mu.Lock()
	object, found := c.objects[userID]
	c.mu.Unlock()
	time.Sleep(200 * time.Microsecond)
	return object, found, nil
}

func (c *conflictStore) Write(_ context.Context, userID, value, ifVersion string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	if current := c.objects[userID]; current.Version != ifVersion {
		c.conflicts++
		return profile.ErrConflict
	}
	c.objects[userID] = profile.Object{Value: value, Version: fmt.Sprint("v", len(value), "-", c.conflicts, "-", time.Now().UnixNano()), ServerOnly: true}
	return nil
}

// Point 7 : trente rencontres distinctes du même joueur complétées en même temps. Les
// écritures du profil se heurtent ; chacune est reprise jusqu'à aboutir, sans panne
// interne ni crédit perdu.
func TestThirtyConcurrentCompletionsRetryOnProfileConflict(t *testing.T) {
	f := newFixture(t)
	store := &conflictStore{objects: map[string]profile.Object{}}
	f.Profiles = &profile.Service{Store: store, Table: f.Table}
	ids := make([]string, 30)
	for i := range ids {
		ids[i] = f.issue(player)
	}
	f.now = f.now.Add(2 * time.Second)
	results := make([]string, len(ids))
	var wg sync.WaitGroup
	for i, id := range ids {
		wg.Go(func() {
			body, err := rpc.Call(context.Background(), f.HandleCompleteEncounter, player, summaryJSON(id, ""))
			results[i] = fmt.Sprint(strings.Contains(body, `"points":`), err)
		})
	}
	wg.Wait()
	for i, result := range results {
		if result != "true <nil>" {
			t.Errorf("complétion n° %d : %s", i, result)
		}
	}
	stored, err := f.Profiles.Load(context.Background(), player)
	if err != nil || stored.TotalKills != 60 || stored.Streak.Kills != 60 || f.boards.weekly[player] != stored.XP || f.statuses(player)[StatusCompleted] != 30 {
		t.Errorf("profil %+v (%v), classement %d, états %v", stored, err, f.boards.weekly[player], f.statuses(player))
	}
	if store.conflicts == 0 {
		t.Error("aucun conflit de version provoqué : le test ne prouve rien")
	}
	t.Logf("%d conflits de version repris", store.conflicts)
}
