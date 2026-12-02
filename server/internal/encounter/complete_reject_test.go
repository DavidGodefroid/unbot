package encounter

import (
	"context"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// forged est un résumé qui détruit les deux robots en un tir.
func forged(id string) string {
	return strings.Replace(summaryJSON(id, ""), `"shots_fired":4`, `"shots_fired":1`, 1)
}

func TestImplausibleSummaryIsRejectedAndFlagged(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	if out := f.complete(t, player, forged(id)); code(out) != "IMPLAUSIBLE" {
		t.Fatalf("résumé falsifié : %v", out)
	}
	stored := f.profiles.profiles[player]
	if f.store.records[id].Status != StatusRejected || stored.XP != 0 || stored.TotalKills != 0 || stored.ExcludedFromLeaderboards ||
		len(f.boards.weekly) != 0 || len(f.cells.kills) != 0 {
		t.Errorf("rencontre %s, profil %+v, classements %v : attendu un rejet sans aucun crédit", f.store.records[id].Status, stored, f.boards.weekly)
	}
	if len(f.store.flags) != 1 || f.store.flags[0].userID != player || f.store.flags[0].rule != RuleShotsFired ||
		!strings.Contains(f.store.flags[0].detail, id) || !strings.Contains(f.store.flags[0].detail, `"min_shots":4`) {
		t.Errorf("signalements : %+v", f.store.flags)
	}
	// Une rencontre rejetée est terminée : même un résumé honnête ne la rouvre pas.
	if out := f.complete(t, player, summaryJSON(id, "")); code(out) != "ALREADY_COMPLETED" || stored.XP != 0 {
		t.Errorf("seconde complétion après un rejet : %v", out)
	}
	// La durée est bornée par le temps écoulé depuis l'émission, à l'horloge du serveur,
	// avec deux secondes de tolérance pour l'horloge du téléphone.
	long := func(id string) string {
		return strings.NewReplacer(`"duration_ms":1167`, `"duration_ms":5000`).Replace(summaryJSON(id, ""))
	}
	early := f.issue(player)
	f.now = f.now.Add(2999 * time.Millisecond)
	if out, _ := f.call(t, f.HandleCompleteEncounter, player, long(early)); code(out) != "IMPLAUSIBLE" || f.store.flags[1].rule != RuleElapsed {
		t.Errorf("durée de 5000 ms déclarée 2999 ms après l'émission : %v, %+v", out, f.store.flags)
	}
	exact := f.issue(player)
	f.now = f.now.Add(3 * time.Second)
	if out, _ := f.call(t, f.HandleCompleteEncounter, player, long(exact)); code(out) != "" {
		t.Errorf("durée égale au temps écoulé plus la tolérance : %v", out)
	}
	// Plus de tirs que la cadence n'en permet : 1267 ms au pistolet, 4 tirs et un chargeur.
	spray := f.issue(player)
	if out := f.complete(t, player, strings.Replace(summaryJSON(spray, ""), `"shots_fired":4`, `"shots_fired":17`, 1)); code(out) != "IMPLAUSIBLE" || f.store.flags[2].rule != RuleShotsExcess {
		t.Errorf("17 tirs de pistolet en 1167 ms : %v, %+v", out, f.store.flags)
	}
}

// 3 échecs en 24 h excluent des classements, sans bannir ; un joueur honnête y figure.
func TestThreeFailuresIn24HoursExcludeFromLeaderboards(t *testing.T) {
	f := newFixture(t)
	if out := f.complete(t, player, summaryJSON(f.issue(player), "")); code(out) != "" || f.boards.weekly[player] != 38 {
		t.Fatalf("première rencontre honnête : %v", out)
	}
	// Deux échecs, puis plus de 24 h : le compteur glisse, pas d'exclusion au troisième.
	for range 2 {
		f.complete(t, player, forged(f.issue(player)))
	}
	f.now = f.now.Add(24 * time.Hour)
	f.complete(t, player, forged(f.issue(player)))
	if f.profiles.profiles[player].ExcludedFromLeaderboards || len(f.boards.removed) != 0 {
		t.Fatal("exclu alors que les trois échecs ne tiennent pas en 24 h")
	}
	// Deux autres dans la même journée : trois en 24 h.
	f.complete(t, player, forged(f.issue(player)))
	if f.profiles.profiles[player].ExcludedFromLeaderboards {
		t.Fatal("exclu au deuxième échec de la fenêtre")
	}
	f.complete(t, player, forged(f.issue(player)))
	if !f.profiles.profiles[player].ExcludedFromLeaderboards || len(f.boards.removed) != 1 || len(f.boards.weekly) != 0 ||
		len(f.warnings) != 1 || !strings.Contains(f.warnings[0], "exclu des classements") {
		t.Fatalf("après trois échecs en 24 h : profil %+v, retraits %v, avertissements %q", f.profiles.profiles[player], f.boards.removed, f.warnings)
	}
	// Pas de bannissement : l'exclu joue et progresse, mais n'écrit plus dans les classements.
	// Les rejets ont terminé sa série : la rencontre rapporte 38 points, comme la première.
	out := f.complete(t, player, summaryJSON(f.issue(player), ""))
	if code(out) != "" || f.profiles.profiles[player].XP != 38+38 || len(f.boards.weekly) != 0 || len(f.boards.best) != 0 {
		t.Errorf("rencontre honnête d'un exclu : %v, classements %v", out, f.boards.weekly)
	}
	// Un quatrième échec ne répète ni l'exclusion ni le retrait.
	f.complete(t, player, forged(f.issue(player)))
	if len(f.boards.removed) != 1 || len(f.warnings) != 1 {
		t.Errorf("exclusion répétée : retraits %v, avertissements %q", f.boards.removed, f.warnings)
	}
	// Un autre joueur, honnête, figure aux classements.
	if out := f.complete(t, otherUser, summaryJSON(f.issue(otherUser), "")); code(out) != "" || f.boards.weekly[otherUser] != 38 || f.boards.best[otherUser] != 38 {
		t.Errorf("joueur honnête : %v, classements %v", out, f.boards.weekly)
	}
}

// Deux complétions simultanées de la même rencontre : un seul crédit.
func TestConcurrentCompletionsCreditOnce(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	codes := make([]string, 16)
	var wg sync.WaitGroup
	for i := range codes {
		wg.Go(func() {
			body, err := rpc.Call(context.Background(), f.HandleCompleteEncounter, player, summaryJSON(id, ""))
			switch {
			case err != nil:
				codes[i] = err.Error()
			case strings.Contains(body, `"points":38`):
				codes[i] = "ok"
			case strings.Contains(body, "ALREADY_COMPLETED"):
				codes[i] = "déjà"
			default:
				codes[i] = body
			}
		})
	}
	wg.Wait()
	counts := map[string]int{}
	for _, c := range codes {
		counts[c]++
	}
	if counts["ok"] != 1 || counts["déjà"] != len(codes)-1 || f.profiles.profiles[player].XP != 38 || f.boards.weekly[player] != 38 || f.cells.kills[sampleCell] != 2 {
		t.Errorf("réponses %v, profil %+v, classement %v", counts, f.profiles.profiles[player], f.boards.weekly)
	}
}

// racingStore simule un autre appel qui ferme la rencontre juste avant le rejet de celui-ci.
type racingStore struct {
	*memoryStore
	status string
}

func (r racingStore) Reject(context.Context, Ref, string, []byte, time.Time, time.Time) (bool, int, error) {
	for _, record := range r.records {
		record.Status = r.status
	}
	return false, 0, nil
}

func TestRejectionLostRaceAndFailures(t *testing.T) {
	for status, want := range map[string]string{StatusCompleted: "ALREADY_COMPLETED", StatusRejected: "ALREADY_COMPLETED", StatusExpired: "EXPIRED"} {
		f := newFixture(t)
		f.Store = racingStore{f.store, status}
		if out := f.complete(t, player, forged(f.issue(player))); code(out) != want || len(f.store.flags) != 0 || len(f.profiles.profiles[player].Settled) != 0 {
			t.Errorf("devancé par un appel qui laisse %q : %v, attendu %s sans effet", status, out, want)
		}
	}
	// Pannes du stockage : panne interne, et rien n'est écrit à moitié.
	for _, method := range []string{"Get", "Reject"} {
		f := newFixture(t)
		id := f.issue(player)
		f.store.fail[method] = errBoom
		f.now = f.now.Add(2 * time.Second)
		if _, err := f.call(t, f.HandleCompleteEncounter, player, forged(id)); err == nil || f.store.records[id].Status != StatusIssued || len(f.store.flags) != 0 {
			t.Errorf("panne de %s : erreur %v, état %s, signalements %v", method, err, f.store.records[id].Status, f.store.flags)
		}
	}
	f := newFixture(t)
	f.profiles.fail = errBoom
	if _, err := f.call(t, f.HandleCompleteEncounter, player, forged(f.issue(player))); err == nil {
		t.Error("lecture du profil en panne : attendu une panne interne")
	}
	// Profil en panne au troisième échec : le rejet et son signalement tiennent, l'appel
	// rend une panne interne, et la tâche de rétention refait l'exclusion.
	f = newFixture(t)
	for range 2 {
		f.complete(t, player, forged(f.issue(player)))
	}
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	f.profiles.failUpdate = errBoom
	if _, err := f.call(t, f.HandleCompleteEncounter, player, forged(id)); err == nil || f.store.records[id].Status != StatusRejected || len(f.store.flags) != 3 {
		t.Fatalf("exclusion en panne : erreur %v, état %s, signalements %d", err, f.store.records[id].Status, len(f.store.flags))
	}
	f.profiles.failUpdate = nil
	if _, _, err := f.Sweep(context.Background()); err != nil || !f.profiles.profiles[player].ExcludedFromLeaderboards || len(f.boards.removed) != 1 {
		t.Errorf("exclusion refaite par la tâche de rétention : %v, profil %+v, retraits %v", err, f.profiles.profiles[player], f.boards.removed)
	}
}
