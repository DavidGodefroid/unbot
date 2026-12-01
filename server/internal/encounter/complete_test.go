package encounter

import (
	"context"
	"encoding/json"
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
		Composition: Composition{ThreatLevel: 3, Robots: []spawn.Robot{{RobotID: 1, Type: "SOLDIER"}, {RobotID: 2, Type: "SCOUT"}}, Pickups: []spawn.Pickup{}},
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
	f.profiles.profiles[player] = &profile.Stored{XP: 890, BestStreak: 30, TotalKills: 57, Streak: score.Streak{Kills: 1, Score: 10}}
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	body, err := rpc.Call(context.Background(), f.HandleCompleteEncounter, player, summaryJSON(id, `,"died":false,"points":99999`))
	// Éclaireur 10 × 1,1 = 11, Soldat 25 × 1,2 = 30 : 41 points recalculés par le serveur,
	// autant d'expérience ; 931 atteint le niveau 3, qui débloque le fusil d'assaut.
	want := `{"api_version":"1.0","points":41,"xp_total":931,"level":3,"streak_score":51,"multiplier":1.3,"unlocked":["ASSAULT_RIFLE"]}`
	if err != nil || body != want {
		t.Fatalf("corps %s, %v\nattendu %s", body, err, want)
	}
	stored := f.profiles.profiles[player]
	if stored.XP != 931 || stored.Level != 3 || stored.BestStreak != 51 || stored.TotalKills != 59 ||
		stored.Streak != (score.Streak{Kills: 3, Score: 51, Groups: 1}) {
		t.Errorf("profil après la rencontre : %+v", stored)
	}
	var result map[string]any
	if f.store.records[id].Status != StatusCompleted || json.Unmarshal(f.store.results[id], &result) != nil ||
		show(result["kills"], result["duration_ms"], result["shots_fired"], result["damage_taken"], result["died"]) != "2 1167 4 38 false" {
		t.Errorf("rencontre %+v, résultat %s", f.store.records[id], f.store.results[id])
	}
	if f.boards.weekly[player] != 41 || f.boards.best[player] != 51 || f.cells.kills[sampleCell] != 2 || len(f.warnings) != 0 {
		t.Errorf("classements %v / %v, kills de cellule %v, avertissements %q", f.boards.weekly, f.boards.best, f.cells.kills, f.warnings)
	}
	// Le groupe suivant est le deuxième de la série.
	out, _ := f.call(t, f.HandleRequestEncounter, player, `{"playable_area_m2":12,"device_tier":"A"}`)
	if show(out["wave"]) != "2" {
		t.Errorf("vague suivante : %v", out["wave"])
	}
}

func TestCompleteEncounterDeathAndPartialGroup(t *testing.T) {
	f := newFixture(t)
	f.profiles.profiles[player] = &profile.Stored{BestStreak: 500, Streak: score.Streak{Kills: 20, Score: 400, Groups: 4}}
	// Mort après avoir détruit l'Éclaireur seul, à ×3 : 30 points. La série est enregistrée
	// puis retombe à zéro ; l'expérience reste.
	died := `{"encounter_id":"%s","duration_ms":334,"shots_fired":1,"kills":[{"robot_id":2,"weapon":"PISTOL","weak_point":true,"at_ms":334}],"damage_taken":100,"died":true}`
	out := f.complete(t, player, fmt.Sprintf(died, f.issue(player)))
	if show(out["points"], out["xp_total"], out["streak_score"], out["multiplier"], out["unlocked"]) != "30 30 430 1 []" {
		t.Errorf("réponse à la mort : %v", out)
	}
	stored := f.profiles.profiles[player]
	if stored.Streak != (score.Streak{}) || stored.BestStreak != 500 || stored.XP != 30 || f.boards.best[player] != 500 {
		t.Errorf("profil après la mort : %+v, classement %v", stored, f.boards.best)
	}
	// Groupe abandonné sans mourir ni tuer : rien ne change, pas même la cellule.
	out = f.complete(t, player, fmt.Sprintf(`{"encounter_id":"%s","duration_ms":10,"shots_fired":0}`, f.issue(player)))
	if code(out) != "" || show(out["points"], out["streak_score"], out["multiplier"]) != "0 0 1" || f.cells.kills[sampleCell] != 1 {
		t.Errorf("groupe abandonné : %v, kills de cellule %v", out, f.cells.kills)
	}
	// Un robot sur deux, sans mourir : la série continue, le groupe ne compte pas.
	partial := `{"encounter_id":"%s","duration_ms":334,"shots_fired":3,"kills":[{"robot_id":2,"weapon":"PISTOL","at_ms":1}]}`
	f.complete(t, player, fmt.Sprintf(partial, f.issue(player)))
	if stored := f.profiles.profiles[player]; stored.Streak != (score.Streak{Kills: 1, Score: 10, Groups: 0}) {
		t.Errorf("série après un groupe partiel : %+v", stored.Streak)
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
	if f.store.records[id].Status != StatusIssued || len(f.store.flags) != 0 {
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
	if out := f.complete(t, player, summaryJSON(theirs, "")); code(out) != "NOT_FOUND" || f.store.records[theirs].Status != StatusIssued {
		t.Errorf("rencontre d'un autre joueur : %v, état %s", out, f.store.records[theirs].Status)
	}
	if out := f.complete(t, otherUser, summaryJSON(theirs, "")); code(out) != "" {
		t.Errorf("le destinataire ne peut plus terminer sa rencontre : %v", out)
	}
	// ALREADY_COMPLETED : une seule fois, sans second crédit.
	mine := f.issue(player)
	first := f.complete(t, player, summaryJSON(mine, ""))
	second := f.complete(t, player, summaryJSON(mine, ""))
	if code(first) != "" || code(second) != "ALREADY_COMPLETED" || f.profiles.profiles[player].XP != 38 || f.boards.weekly[player] != 38 {
		t.Errorf("double complétion : %v puis %v, profil %+v", first, second, f.profiles.profiles[player])
	}
	// EXPIRED : dans l'heure, pas après. À l'heure juste, la rencontre vaut encore.
	onTime, late, swept := f.issue(player), f.issue(player), f.issue(player)
	f.store.records[swept].Status = StatusExpired // marquée par la tâche de rétention
	f.now = f.now.Add(time.Hour - 2*time.Second)
	if out := f.complete(t, player, summaryJSON(onTime, "")); code(out) != "" {
		t.Errorf("complétion à une heure juste : %v", out)
	}
	f.now = f.now.Add(-time.Second)
	for _, id := range []string{late, swept} {
		if out := f.complete(t, player, summaryJSON(id, "")); code(out) != "EXPIRED" {
			t.Errorf("complétion après une heure : %v", out)
		}
	}
	if f.store.records[late].Status != StatusIssued || f.profiles.profiles[player].TotalKills != 4 || len(f.store.flags) != 0 {
		t.Errorf("une complétion tardive a eu un effet : %+v", f.profiles.profiles[player])
	}
}
