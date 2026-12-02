package encounter

import (
	"context"
	"fmt"
	"strings"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// issue pose une rencontre délivrée à userID à l'heure courante : Soldat (n° 1) et Éclaireur (n° 2).
func (f *fixture) issue(userID string) string {
	id, _ := newID(f.Entropy)
	f.store.records[id] = &Record{
		ID: id, UserID: userID, Cell: sampleCell, Seed: 1, Wave: 1, Status: StatusIssued,
		IssuedAt: f.now, ExpiresAt: f.now.Add(time.Hour),
		Composition: Composition{Robots: []spawn.Robot{{RobotID: 1, Type: "SOLDIER"}, {RobotID: 2, Type: "SCOUT"}}, Pickups: []spawn.Pickup{}},
	}
	return id
}

// summaryJSON est un résumé honnête de la rencontre de issue, au pistolet : Éclaireur puis
// Soldat, 4 balles, 140 points de vie à 120 par seconde soit 1167 ms au moins.
func summaryJSON(id string, extra string) string {
	return `{"encounter_id":"` + id + `","duration_ms":1167,"shots_fired":4,"kills":[` +
		`{"robot_id":2,"weapon":"PISTOL","weak_point":true,"at_ms":400},` +
		`{"robot_id":1,"weapon":"PISTOL","weak_point":false,"at_ms":1167}],"damage_taken":38` + extra + `}`
}

// complete termine la rencontre deux secondes après son émission.
func (f *fixture) complete(t *testing.T, userID, payload string) map[string]any {
	t.Helper()
	f.now = f.now.Add(2 * time.Second)
	out, err := f.call(t, f.HandleCompleteEncounter, userID, payload)
	if err != nil {
		t.Fatalf("panne interne : %v", err)
	}
	return out
}

func TestCompleteEncounterNominal(t *testing.T) {
	f := newFixture(t)
	// Niveau 2 à 10 points du niveau 3 ; un robot déjà détruit dans la série.
	f.store.players[player] = &profile.State{XP: 890, BestStreak: 30, TotalKills: 57, Streak: score.Streak{Kills: 1, Score: 10}}
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	body, err := rpc.Call(context.Background(), f.HandleCompleteEncounter, player, summaryJSON(id, `,"died":false,"points":99999`))
	// Éclaireur 10 × 1,1 = 11, Soldat 25 × 1,2 = 30 : 41 points recalculés par le serveur,
	// autant d'expérience ; 931 atteint le niveau 3, qui débloque le fusil d'assaut.
	want := `{"api_version":"1.0","points":41,"xp_total":931,"level":3,"streak_score":51,"multiplier":1.3,"unlocked":["ASSAULT_RIFLE"]}`
	if err != nil || body != want {
		t.Fatalf("corps %s, %v\nattendu %s", body, err, want)
	}
	state := f.state(player)
	if state.XP != 931 || state.BestStreak != 51 || state.TotalKills != 59 || state.Streak != (score.Streak{Kills: 3, Score: 51, Groups: 1}) {
		t.Errorf("état du joueur après la rencontre : %+v", state)
	}
	record, result := f.store.records[id], decodeOutcome(f.store.records[id].Result)
	if record.Status != StatusCompleted || !f.store.completedAt[id].Equal(f.now) || f.store.cellKills[id] != 2 || len(result.SummarySHA256) != 64 ||
		show(result.Output.Points, result.Kills, result.DurationMs, result.ShotsFired, result.DamageTaken, result.Died) != "41 2 1167 4 38 false" {
		t.Errorf("rencontre %+v, résultat %s", record, record.Result)
	}
	// Une seule transaction, puis les projections : classements et copie du profil.
	if f.store.commits != 1 || len(f.store.pending) != 0 || f.boards.weekly[player] != 41 || f.boards.best[player] != 51 ||
		f.store.kills[sampleCell] != 2 || f.mirror.objects[player].XP != 931 || len(f.warnings) != 0 {
		t.Errorf("%d transaction(s), file %v, classements %v / %v, kills de cellule %v, copie %+v, avertissements %q",
			f.store.commits, f.store.pending, f.boards.weekly, f.boards.best, f.store.kills, f.mirror.objects[player], f.warnings)
	}
	// Le groupe suivant est le deuxième de la série.
	out, _ := f.call(t, f.HandleRequestEncounter, player, `{"playable_area_m2":12,"device_tier":"A"}`)
	if show(out["wave"]) != "2" {
		t.Errorf("vague suivante : %v", out["wave"])
	}
}

// Fin de série : la mort la termine ; un résumé partiel ou vide, non.
func TestCompleteEncounterDeathAndPartialGroup(t *testing.T) {
	f := newFixture(t)
	f.store.players[player] = &profile.State{BestStreak: 500, Streak: score.Streak{Kills: 20, Score: 400, Groups: 4}, LoanedWeapons: []string{"SNIPER_RIFLE"}}
	// Mort après avoir détruit l'Éclaireur seul, à ×3 : 30 points. La série est enregistrée
	// puis retombe à zéro, les armes prêtées avec elle ; l'expérience reste.
	died := `{"encounter_id":"%s","duration_ms":334,"shots_fired":1,"kills":[{"robot_id":2,"weapon":"PISTOL","weak_point":true,"at_ms":334}],"damage_taken":100,"died":true}`
	out := f.complete(t, player, fmt.Sprintf(died, f.issue(player)))
	if show(out["points"], out["xp_total"], out["streak_score"], out["multiplier"], out["unlocked"]) != "30 30 430 1 []" {
		t.Errorf("réponse à la mort : %v", out)
	}
	state := f.state(player)
	if state.Streak != (score.Streak{}) || len(state.LoanedWeapons) != 0 || state.BestStreak != 500 || state.XP != 30 || f.boards.best[player] != 500 {
		t.Errorf("état après la mort : %+v, classement %v", state, f.boards.best)
	}
	// Un robot sur deux, sans mourir : la série continue, le groupe ne compte pas, et le
	// budget du groupe suivant ne monte pas (« wave » reste à 1).
	partial := `{"encounter_id":"%s","duration_ms":334,"shots_fired":3,"kills":[{"robot_id":2,"weapon":"PISTOL","at_ms":1}]}`
	f.complete(t, player, fmt.Sprintf(partial, f.issue(player)))
	if state := f.state(player); state.Streak != (score.Streak{Kills: 1, Score: 10, Groups: 0}) {
		t.Errorf("série après un groupe partiel : %+v", state.Streak)
	}
	// Résumé vide sans mourir : accepté (limite assumée de la v1), rien ne change, pas même
	// la cellule ; la série continue.
	out = f.complete(t, player, fmt.Sprintf(`{"encounter_id":"%s","duration_ms":10,"shots_fired":0}`, f.issue(player)))
	if code(out) != "" || show(out["points"], out["streak_score"], out["multiplier"]) != "0 10 1.1" || f.store.kills[sampleCell] != 2 {
		t.Errorf("résumé vide : %v, kills de cellule %v", out, f.store.kills)
	}
	if _, wave := f.request(t, player); wave != "1" || f.state(player).Streak != (score.Streak{Kills: 1, Score: 10}) {
		t.Errorf("après deux résumés incomplets : vague %s, série %+v", wave, f.state(player).Streak)
	}
}

func TestCompleteEncounterInvalidArgument(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	kill := func(body string) string {
		return `{"encounter_id":"` + id + `","duration_ms":1167,"shots_fired":4,"kills":[` + body + `]}`
	}
	payloads := []string{
		``, `{}`,
		`{"duration_ms":1167,"shots_fired":4}`,                               // identifiant absent
		`{"encounter_id":"abc","duration_ms":1167,"shots_fired":4}`,          // pas un UUID
		`{"encounter_id":42,"duration_ms":1167,"shots_fired":4}`,             //
		`{"encounter_id":"` + id + `","shots_fired":4}`,                      // durée absente
		`{"encounter_id":"` + id + `","duration_ms":-1,"shots_fired":4}`,     //
		`{"encounter_id":"` + id + `","duration_ms":1167.5,"shots_fired":4}`, // durée non entière
		`{"encounter_id":"` + id + `","duration_ms":"1167","shots_fired":4}`, //
		`{"encounter_id":"` + id + `","duration_ms":1167}`,                   // tirs absents
		`{"encounter_id":"` + id + `","duration_ms":1167,"shots_fired":-4}`,  //
		`{"encounter_id":"` + id + `","duration_ms":1167,"shots_fired":4,"damage_taken":-1}`,
		`{"encounter_id":"` + id + `","duration_ms":1167,"shots_fired":4,"died":"non"}`,
		`{"encounter_id":"` + id + `","duration_ms":1167,"shots_fired":4,"kills":{"robot_id":1}}`,
		kill(`7`),
		kill(`{"robot_id":1,"weapon":"SHOTGUN","at_ms":10}`),               // arme hors de l'énumération
		kill(`{"robot_id":1,"weapon":"pistol","at_ms":10}`),                // casse
		kill(`{"robot_id":1,"at_ms":10}`),                                  // arme absente
		kill(`{"robot_id":1,"weapon":"PISTOL","at_ms":-1}`),                //
		kill(`{"robot_id":"1","weapon":"PISTOL","at_ms":10}`),              //
		kill(`{"robot_id":1,"weapon":"PISTOL","weak_point":1,"at_ms":10}`), //
		kill(`{"robot_id":1,"WEAPON":"PISTOL","at_ms":10}`),                // nom de champ sensible à la casse
	}
	for _, payload := range payloads {
		if out := f.complete(t, player, payload); code(out) != "INVALID_ARGUMENT" {
			t.Errorf("entrée %s : %v, attendu INVALID_ARGUMENT", payload, out)
		}
	}
	if f.store.records[id].Status != StatusIssued || len(f.store.flags) != 0 || f.store.commits != 0 {
		t.Errorf("une entrée mal formée a changé la rencontre (%s) ou ajouté un signalement", f.store.records[id].Status)
	}
	// La rencontre reste jouable ; l'identifiant est accepté en majuscules.
	if out := f.complete(t, player, summaryJSON(strings.ToUpper(id), "")); code(out) != "" {
		t.Errorf("identifiant en majuscules : %v", out)
	}
	if out, _ := f.call(t, f.HandleCompleteEncounter, "", summaryJSON(id, "")); code(out) != "UNAUTHENTICATED" {
		t.Errorf("sans session : %v", out)
	}
	if out, _ := f.call(t, f.HandleCompleteEncounter, player, `{"api_version":"2.0"}`); code(out) != "VERSION_MISMATCH" {
		t.Errorf("autre majeur : %v", out)
	}
}

func TestCompleteEncounterNotFoundAlreadyCompletedExpired(t *testing.T) {
	f := newFixture(t)
	// NOT_FOUND : rencontre inconnue, ou délivrée à un autre joueur (qui la garde intacte).
	if out := f.complete(t, player, summaryJSON("7c9e6679-7425-40de-944b-e07fc1f90ae7", "")); code(out) != "NOT_FOUND" {
		t.Errorf("rencontre inconnue : %v", out)
	}
	theirs := f.issue(otherUser)
	if out := f.complete(t, player, summaryJSON(theirs, "")); code(out) != "NOT_FOUND" || f.store.records[theirs].Status != StatusIssued || len(f.store.players) != 0 {
		t.Errorf("rencontre d'un autre joueur : %v, état %s", out, f.store.records[theirs].Status)
	}
	if out := f.complete(t, otherUser, summaryJSON(theirs, "")); code(out) != "" {
		t.Errorf("le destinataire ne peut plus terminer sa rencontre : %v", out)
	}
	// ALREADY_COMPLETED : une seule fois, sans second crédit. Un autre résumé de la même
	// rencontre est refusé (le rejeu du même résumé est dans replay_test.go).
	mine := f.issue(player)
	first := f.complete(t, player, summaryJSON(mine, ""))
	second := f.complete(t, player, summaryJSON(mine, `,"died":true`))
	if code(first) != "" || code(second) != "ALREADY_COMPLETED" || f.state(player).XP != 38 || f.boards.weekly[player] != 38 || f.state(player).Streak.Kills != 2 {
		t.Errorf("double complétion : %v puis %v, état %+v", first, second, f.state(player))
	}
	// EXPIRED : dans l'heure, pas après. À l'heure juste, la rencontre vaut encore.
	onTime, late, swept := f.issue(player), f.issue(player), f.issue(player)
	f.store.records[swept].Status = StatusExpired // marquée par la tâche de rétention
	f.now = f.now.Add(time.Hour - 2*time.Second)
	if out := f.complete(t, player, summaryJSON(onTime, "")); code(out) != "" || f.state(player).Streak.Kills != 4 {
		t.Errorf("complétion à une heure juste : %v", out)
	}
	f.now = f.now.Add(-time.Second)
	if out := f.complete(t, player, summaryJSON(swept, "")); code(out) != "EXPIRED" || f.state(player).Streak.Kills != 4 {
		t.Errorf("complétion d'une rencontre expirée par la tâche : %v, série %+v", out, f.state(player).Streak)
	}
	// Échue et encore « issued » : la complétion tardive constate l'échéance. La rencontre
	// passe à « expired » et la série se termine, sans crédit ni signalement.
	if out := f.complete(t, player, summaryJSON(late, "")); code(out) != "EXPIRED" {
		t.Errorf("complétion après une heure : %v", out)
	}
	state := f.state(player)
	if f.store.records[late].Status != StatusExpired || f.store.records[late].Result != nil || state.TotalKills != 4 || state.XP != 38+45 ||
		state.Streak != (score.Streak{}) || len(f.store.flags) != 0 || f.mirror.objects[player].Streak != (score.Streak{}) {
		t.Errorf("complétion tardive : rencontre %+v, état %+v", f.store.records[late], state)
	}
	if out := f.complete(t, player, summaryJSON(late, "")); code(out) != "EXPIRED" {
		t.Errorf("rejeu d'une complétion tardive : %v", out)
	}
}
