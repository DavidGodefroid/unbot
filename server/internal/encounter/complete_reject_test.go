package encounter

import (
	"context"
	"reflect"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// forged est un résumé qui détruit les deux robots en un tir.
func forged(id string) string {
	return strings.Replace(summaryJSON(id, ""), `"shots_fired":4`, `"shots_fired":1`, 1)
}

func TestImplausibleSummaryIsRejectedAndFlagged(t *testing.T) {
	f := newFixture(t)
	f.store.players[player] = &profile.State{Streak: score.Streak{Kills: 5, Score: 90, Groups: 2}, LoanedWeapons: []string{"ASSAULT_RIFLE"}, BestStreak: 90}
	id := f.issue(player)
	if out := f.complete(t, player, forged(id)); code(out) != "IMPLAUSIBLE" {
		t.Fatalf("résumé falsifié : %v", out)
	}
	// Rejet sans aucun crédit, d'un bloc : état, signalement, fin de la série.
	state := f.state(player)
	if f.store.records[id].Status != StatusRejected || f.store.records[id].Result != nil || state.XP != 0 || state.TotalKills != 0 ||
		state.ExcludedFromLeaderboards || len(f.boards.weekly) != 0 || len(f.store.kills) != 0 || f.store.commits != 1 {
		t.Errorf("rencontre %+v, état %+v, classements %v : attendu un rejet sans aucun crédit", f.store.records[id], state, f.boards.weekly)
	}
	if state.Streak != (score.Streak{}) || len(state.LoanedWeapons) != 0 || state.BestStreak != 90 {
		t.Errorf("un rejet termine la série : %+v", state)
	}
	if len(f.store.flags) != 1 || f.store.flags[0].userID != player || f.store.flags[0].rule != RuleShotsFired ||
		!strings.Contains(f.store.flags[0].detail, id) || !strings.Contains(f.store.flags[0].detail, `"min_shots":4`) {
		t.Errorf("signalements : %+v", f.store.flags)
	}
	// Une rencontre rejetée est terminée : même un résumé honnête ne la rouvre pas, et le
	// rejeu du résumé falsifié ne signale pas deux fois.
	for _, payload := range []string{summaryJSON(id, ""), forged(id)} {
		if out := f.complete(t, player, payload); code(out) != "ALREADY_COMPLETED" || f.state(player).XP != 0 || len(f.store.flags) != 1 {
			t.Errorf("seconde complétion après un rejet : %v", out)
		}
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
	if out := f.complete(t, player, summaryJSON(f.issue(player), "")); code(out) != "" || f.boards.weekly[player] != 38 || f.boards.best[player] != 38 {
		t.Fatalf("première rencontre honnête : %v", out)
	}
	// Deux échecs, puis plus de 24 h : le compteur glisse, pas d'exclusion au troisième.
	for range 2 {
		f.complete(t, player, forged(f.issue(player)))
	}
	f.now = f.now.Add(24 * time.Hour)
	f.complete(t, player, forged(f.issue(player)))
	if f.state(player).ExcludedFromLeaderboards || f.boards.best[player] != 38 {
		t.Fatal("exclu alors que les trois échecs ne tiennent pas en 24 h")
	}
	// Deux autres dans la même journée : trois en 24 h.
	f.complete(t, player, forged(f.issue(player)))
	if f.state(player).ExcludedFromLeaderboards {
		t.Fatal("exclu au deuxième échec de la fenêtre")
	}
	f.complete(t, player, forged(f.issue(player)))
	if !f.state(player).ExcludedFromLeaderboards || len(f.boards.weekly) != 0 || len(f.boards.best) != 0 || !f.mirror.objects[player].ExcludedFromLeaderboards ||
		len(f.warnings) != 1 || !strings.Contains(f.warnings[0], "exclu des classements") {
		t.Fatalf("après trois échecs en 24 h : état %+v, classements %v / %v, avertissements %q", f.state(player), f.boards.weekly, f.boards.best, f.warnings)
	}
	// Pas de bannissement : l'exclu joue et progresse, mais n'a plus de ligne aux classements.
	// Les rejets ont terminé sa série : la rencontre rapporte 38 points, comme la première.
	out := f.complete(t, player, summaryJSON(f.issue(player), ""))
	if code(out) != "" || f.state(player).XP != 38+38 || len(f.boards.weekly) != 0 || len(f.boards.best) != 0 {
		t.Errorf("rencontre honnête d'un exclu : %v, classements %v", out, f.boards.weekly)
	}
	// Un quatrième échec ne répète pas l'exclusion.
	f.complete(t, player, forged(f.issue(player)))
	if len(f.warnings) != 1 || len(f.boards.weekly) != 0 {
		t.Errorf("exclusion répétée : avertissements %q", f.warnings)
	}
	// Un autre joueur, honnête, figure aux classements.
	if out := f.complete(t, otherUser, summaryJSON(f.issue(otherUser), "")); code(out) != "" || f.boards.weekly[otherUser] != 38 || f.boards.best[otherUser] != 38 {
		t.Errorf("joueur honnête : %v, classements %v", out, f.boards.weekly)
	}
}

// 100 complétions simultanées de la même rencontre : un seul crédit. La moitié envoie le
// même résumé, l'autre un résumé honnête différent : le premier arrivé est crédité, ses
// rejeux reçoivent sa sortie, les autres ALREADY_COMPLETED.
func TestConcurrentCompletionsCreditOnce(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	codes := make([]string, 100)
	var wg sync.WaitGroup
	for i := range codes {
		wg.Go(func() {
			payload := summaryJSON(id, "")
			if i%2 == 1 {
				payload = strings.Replace(payload, `"damage_taken":38`, `"damage_taken":39`, 1)
			}
			body, err := rpc.Call(context.Background(), f.HandleCompleteEncounter, player, payload)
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
	state := f.state(player)
	if counts["ok"] != 50 || counts["déjà"] != 50 || state.XP != 38 || state.TotalKills != 2 || f.boards.weekly[player] != 38 ||
		f.store.kills[sampleCell] != 2 || len(f.store.pending) != 0 || f.boards.writes != 2 {
		t.Errorf("réponses %v, état %+v, classement %v, %d écriture(s) de classement", counts, state, f.boards.weekly, f.boards.writes)
	}
}

// racingStore simule un autre appel qui règle la rencontre pendant que celui-ci attend
// son verrou : à l'entrée de la transaction, la rencontre a déjà pris l'état voulu.
type racingStore struct {
	*memoryStore
	status string
	result []byte
}

func (r racingStore) Tx(ctx context.Context, fn func(tx Tx) error) error {
	r.mu.Lock()
	for _, record := range r.records {
		record.Status, record.Result = r.status, r.result
	}
	r.mu.Unlock()
	return r.memoryStore.Tx(ctx, fn)
}

// Une complétion, honnête ou falsifiée, devancée par un appel qui a laissé la rencontre
// « rejected », « completed » ou « expired » est sans effet : ni crédit, ni signalement,
// ni fin de série, ni projection.
func TestCompletionThatLostTheRaceHasNoEffect(t *testing.T) {
	credited := []byte(`{"output":{"points":38,"xp_total":38,"level":1,"streak_score":38,"multiplier":1.2,"unlocked":[]},"summary_sha256":"autre"}`)
	for status, want := range map[string]string{StatusCompleted: "ALREADY_COMPLETED", StatusRejected: "ALREADY_COMPLETED", StatusExpired: "EXPIRED"} {
		for label, payload := range map[string]func(string) string{"honnête": func(id string) string { return summaryJSON(id, "") }, "falsifié": forged} {
			f := newFixture(t)
			before := profile.State{UserID: player, XP: 500, Streak: score.Streak{Kills: 3, Score: 60, Groups: 1}, LoanedWeapons: []string{"SNIPER_RIFLE"}}
			f.store.players[player] = cloneState(&before)
			race := racingStore{memoryStore: f.store, status: status}
			if status == StatusCompleted {
				race.result = credited
			}
			f.Store = race
			out := f.complete(t, player, payload(f.issue(player)))
			if code(out) != want || len(f.store.flags) != 0 || !reflect.DeepEqual(f.state(player), before) || len(f.store.pending) != 0 ||
				len(f.boards.weekly) != 0 || len(f.store.kills) != 0 || len(f.mirror.objects) != 0 {
				t.Errorf("résumé %s devancé par un appel qui laisse %q : %v, état %+v ; attendu %s sans effet", label, status, out, f.state(player), want)
			}
		}
	}
}

// Une panne en cours de transaction n'écrit rien à moitié : l'appel rend une panne
// interne, tout est comme avant, et le rejeu refait tout.
func TestFailedSettlementChangesNothing(t *testing.T) {
	payloads := map[string]func(string) string{"honnête": func(id string) string { return summaryJSON(id, "") }, "falsifié": forged}
	for _, method := range []string{"Tx", "Encounter", "Player", "Flag", "AddKills", "Close", "SavePlayer", "Enqueue", "Commit"} {
		for label, payload := range payloads {
			// Le signalement ne vaut que pour un rejet, les kills de cellule pour un crédit.
			if (method == "Flag" && label != "falsifié") || (method == "AddKills" && label != "honnête") {
				continue
			}
			f := newFixture(t)
			before := profile.State{UserID: player, XP: 500, Streak: score.Streak{Kills: 3, Score: 60, Groups: 1}}
			f.store.players[player] = cloneState(&before)
			id := f.issue(player)
			f.now = f.now.Add(2 * time.Second)
			f.store.fail[method] = errBoom
			if _, err := f.call(t, f.HandleCompleteEncounter, player, payload(id)); err == nil {
				t.Errorf("%s, panne de %s : attendu une panne interne", label, method)
			}
			if f.store.records[id].Status != StatusIssued || f.store.records[id].Result != nil || len(f.store.flags) != 0 || len(f.store.pending) != 0 ||
				len(f.store.kills) != 0 || !reflect.DeepEqual(f.state(player), before) || len(f.boards.weekly) != 0 {
				t.Errorf("%s, panne de %s : rencontre %+v, signalements %v, file %v, état %+v", label, method, f.store.records[id], f.store.flags, f.store.pending, f.state(player))
			}
			// Le rejeu refait tout, une fois.
			delete(f.store.fail, method)
			out, err := f.call(t, f.HandleCompleteEncounter, player, payload(id))
			wantCode, wantStatus := "", StatusCompleted
			if label == "falsifié" {
				wantCode, wantStatus = "IMPLAUSIBLE", StatusRejected
			}
			if err != nil || code(out) != wantCode || f.store.records[id].Status != wantStatus {
				t.Errorf("%s, rejeu après une panne de %s : %v, %v, état %s", label, method, out, err, f.store.records[id].Status)
			}
		}
	}
	// Cellule en panne : la complétion échoue en entier, elle aussi.
	f := newFixture(t)
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	f.cells.fail = errBoom
	if _, err := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(id, "")); err == nil || f.store.records[id].Status != StatusIssued || f.state(player).XP != 0 {
		t.Errorf("cellule en panne : erreur %v, rencontre %s, état %+v", err, f.store.records[id].Status, f.state(player))
	}
	// Résultat illisible d'une rencontre terminée : panne interne, pas un second crédit.
	f = newFixture(t)
	id = f.issue(player)
	f.store.records[id].Status, f.store.records[id].Result = StatusCompleted, []byte(`{`)
	if _, err := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(id, "")); err == nil || len(f.store.players) != 0 {
		t.Errorf("résultat illisible : erreur %v", err)
	}
}
