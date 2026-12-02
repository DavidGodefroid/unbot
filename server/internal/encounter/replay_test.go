package encounter

import (
	"context"
	"reflect"
	"strings"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// Rejeu : une rencontre « completed » rejouée par son joueur avec le même résumé rend la
// sortie d'origine, même corps JSON, sans rien créditer ni projeter ; avec un autre
// résumé, ALREADY_COMPLETED.
func TestReplayReturnsTheOriginalOutput(t *testing.T) {
	f := newFixture(t)
	f.store.players[player] = &profile.State{XP: 890, Streak: score.Streak{Kills: 1, Score: 10}}
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	first, err := rpc.Call(context.Background(), f.HandleCompleteEncounter, player, summaryJSON(id, ""))
	if err != nil || !strings.Contains(first, `"points":41`) {
		t.Fatalf("complétion : %s, %v", first, err)
	}
	settled, writes := f.state(player), f.boards.writes
	// Le même résumé, écrit autrement : ordre des champs, espaces, champ inconnu,
	// identifiant en majuscules, valeurs par défaut explicites.
	same := []string{
		summaryJSON(id, ""),
		summaryJSON(strings.ToUpper(id), `,"died":false,"inconnu":{"a":1}`),
		`{ "damage_taken": 38, "kills": [ {"at_ms":400,"weak_point":true,"weapon":"PISTOL","robot_id":2},
			{"robot_id":1,"weapon":"PISTOL","at_ms":1167} ], "shots_fired": 4, "duration_ms": 1167, "encounter_id": "` + id + `" }`,
	}
	// Bien plus tard : l'état du joueur a changé, la sortie rejouée reste celle d'origine.
	f.now = f.now.Add(3 * time.Hour)
	for _, payload := range same {
		again, err := rpc.Call(context.Background(), f.HandleCompleteEncounter, player, payload)
		if err != nil || again != first {
			t.Errorf("rejeu de %s : %s, %v\nattendu la sortie d'origine %s", payload, again, err, first)
		}
	}
	// Un autre résumé de la même rencontre : chaque champ compte.
	different := []string{
		summaryJSON(id, `,"died":true`),
		strings.Replace(summaryJSON(id, ""), `"damage_taken":38`, `"damage_taken":37`, 1),
		strings.Replace(summaryJSON(id, ""), `"shots_fired":4`, `"shots_fired":5`, 1),
		strings.Replace(summaryJSON(id, ""), `"duration_ms":1167`, `"duration_ms":1168`, 1),
		strings.Replace(summaryJSON(id, ""), `"weak_point":true`, `"weak_point":false`, 1),
		strings.Replace(summaryJSON(id, ""), `"at_ms":400`, `"at_ms":401`, 1),
		forged(id),
	}
	for _, payload := range different {
		if out, err := f.call(t, f.HandleCompleteEncounter, player, payload); err != nil || code(out) != "ALREADY_COMPLETED" {
			t.Errorf("autre résumé %s : %v, %v ; attendu ALREADY_COMPLETED", payload, out, err)
		}
	}
	// Un autre joueur ne lit pas la sortie d'une rencontre qui n'est pas la sienne.
	if out, _ := f.call(t, f.HandleCompleteEncounter, otherUser, summaryJSON(id, "")); code(out) != "NOT_FOUND" {
		t.Errorf("rejeu par un autre joueur : %v", out)
	}
	if !reflect.DeepEqual(f.state(player), settled) || f.boards.writes != writes || len(f.store.flags) != 0 || len(f.store.pending) != 0 || f.store.kills[sampleCell] != 2 {
		t.Errorf("un rejeu a eu un effet : état %+v, attendu %+v ; signalements %v", f.state(player), settled, f.store.flags)
	}
}

// La transaction validée mais la réponse perdue (ici : la validation en panne, puis le
// rejeu) : le crédit est fait une fois, et le rejeu rend ce que le premier appel aurait rendu.
func TestLostResponseIsReplayedWithoutASecondCredit(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	// La validation échoue : rien n'a changé, le rejeu refait tout.
	f.store.fail["Commit"] = errBoom
	if _, err := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(id, "")); err == nil || f.state(player).XP != 0 || f.store.records[id].Status != StatusIssued {
		t.Fatalf("validation en panne : %v, état %+v", err, f.state(player))
	}
	delete(f.store.fail, "Commit")
	// La transaction est validée, les projections échouent, la réponse se perd.
	f.boards.fail = errBoom
	lost, err := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(id, ""))
	if err != nil || code(lost) != "" || len(f.boards.weekly) != 0 {
		t.Fatalf("complétion : %v, %v", lost, err)
	}
	f.boards.fail = nil
	replayed, err := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(id, ""))
	state := f.state(player)
	if err != nil || !reflect.DeepEqual(replayed, lost) || state.XP != 38 || state.TotalKills != 2 || state.Streak.Kills != 2 || f.store.kills[sampleCell] != 2 {
		t.Errorf("rejeu : %v, %v ; état %+v ; attendu la sortie d'origine %v et un seul crédit", replayed, err, state, lost)
	}
	// Le rejeu ne projette rien lui-même : c'est le rattrapage qui écrit les classements.
	if len(f.boards.weekly) != 0 || len(f.store.pending) != 3 {
		t.Errorf("après le rejeu : classements %v, file %v", f.boards.weekly, f.store.pending)
	}
	f.now = f.now.Add(15 * time.Second) // l'échéance de la projection qui a échoué
	if _, err := f.Drain(context.Background()); err != nil || f.boards.weekly[player] != 38 || f.boards.best[player] != 38 {
		t.Errorf("rattrapage : %v, classements %v / %v", err, f.boards.weekly, f.boards.best)
	}
}
