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
	out := f.complete(t, player, summaryJSON(f.issue(player), ""))
	if code(out) != "" || f.profiles.profiles[player].XP != 38+12+33 || len(f.boards.weekly) != 0 || len(f.boards.best) != 0 {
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

// racingStore simule un autre appel qui ferme la rencontre juste avant celui-ci.
type racingStore struct {
	*memoryStore
	status string
}

func (r racingStore) Close(_ context.Context, id, _ string) (bool, error) {
	r.records[id].Status = r.status
	return false, nil
}

func TestCompleteEncounterLostRaceAndFailures(t *testing.T) {
	for status, want := range map[string]string{StatusCompleted: "ALREADY_COMPLETED", StatusRejected: "ALREADY_COMPLETED", StatusExpired: "EXPIRED"} {
		for _, payload := range []func(string) string{forged, func(id string) string { return summaryJSON(id, "") }} {
			f := newFixture(t)
			f.Store = racingStore{f.store, status}
			if out := f.complete(t, player, payload(f.issue(player))); code(out) != want || len(f.store.flags) != 0 || len(f.profiles.profiles[player].UnlockedWeapons) != 0 {
				t.Errorf("devancé par un appel qui laisse %q : %v, attendu %s sans effet", status, out, want)
			}
		}
	}
	// Pannes du stockage : panne interne (le signalement ne sert qu'aux résumés falsifiés).
	for _, method := range []string{"Get", "Close", "Flag"} {
		for _, payload := range []func(string) string{forged, func(id string) string { return summaryJSON(id, "") }} {
			f := newFixture(t)
			id := f.issue(player)
			f.store.fail[method] = errBoom
			f.now = f.now.Add(2 * time.Second)
			_, err := f.call(t, f.HandleCompleteEncounter, player, payload(id))
			flagOnHonest := method == "Flag" && f.store.records[id].Status == StatusCompleted
			if (err == nil) != flagOnHonest || len(f.boards.removed) != 0 {
				t.Errorf("panne de %s : erreur %v, état %s", method, err, f.store.records[id].Status)
			}
		}
	}
	// Profil en panne après la fermeture : la rencontre est rouverte, puis rejouée avec succès.
	f := newFixture(t)
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	f.profiles.failUpdate = errBoom
	if _, err := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(id, "")); err == nil || f.store.records[id].Status != StatusIssued {
		t.Fatalf("profil en panne : erreur %v, état %s ; attendu une rencontre rouverte", err, f.store.records[id].Status)
	}
	f.store.fail["Reopen"] = errBoom
	if _, err := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(id, "")); err == nil || len(f.warnings) != 1 || !strings.Contains(f.warnings[0], "réouverture impossible") {
		t.Errorf("réouverture en panne : erreur %v, avertissements %q", err, f.warnings)
	}
	f.profiles.fail = errBoom
	if _, err := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(f.issue(player), "")); err == nil {
		t.Error("lecture du profil en panne : attendu une panne interne")
	}
	// Écritures dérivées en panne : le crédit tient, chaque échec est journalisé.
	f = newFixture(t)
	f.store.fail["SetResult"], f.boards.fail, f.cells.fail = errBoom, errBoom, errBoom
	if out := f.complete(t, player, summaryJSON(f.issue(player), "")); code(out) != "" || f.profiles.profiles[player].XP != 38 || len(f.warnings) != 3 {
		t.Errorf("écritures dérivées en panne : %v, avertissements %q", out, f.warnings)
	}
	// Exclusion en panne : le rejet tient, l'exclusion est retentée à l'échec suivant.
	f = newFixture(t)
	for range 2 {
		f.complete(t, player, forged(f.issue(player)))
	}
	id = f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	f.profiles.failUpdate = errBoom
	if _, err := f.call(t, f.HandleCompleteEncounter, player, forged(id)); err == nil || f.store.records[id].Status != StatusRejected {
		t.Errorf("exclusion en panne : erreur %v, état %s", err, f.store.records[id].Status)
	}
	f.profiles.failUpdate, f.boards.fail = nil, errBoom
	if out := f.complete(t, player, forged(f.issue(player))); code(out) != "IMPLAUSIBLE" || !f.profiles.profiles[player].ExcludedFromLeaderboards || len(f.warnings) != 2 {
		t.Errorf("exclusion retentée : %v, profil %+v, avertissements %q", out, f.profiles.profiles[player], f.warnings)
	}
}
