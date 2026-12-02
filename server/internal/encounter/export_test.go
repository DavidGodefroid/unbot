package encounter

import (
	"context"
	"errors"
	"strings"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// fakeAccounts rend un compte par joueur.
type fakeAccounts struct {
	accounts map[string]Account
	fail     error
}

func (f fakeAccounts) Account(_ context.Context, userID string) (Account, error) {
	return f.accounts[userID], f.fail
}

// exporting prépare deux joueurs qui ont chacun joué, et leurs comptes.
func exporting(t *testing.T) *fixture {
	t.Helper()
	f := newFixture(t)
	created := time.Date(2026, 11, 30, 9, 0, 0, 0, time.FixedZone("CET", 3600))
	f.Accounts = fakeAccounts{accounts: map[string]Account{
		player:    {Username: "genere", DisplayName: "Pseudo", CreatedAt: created, UpdatedAt: created.Add(time.Hour), Linked: []string{"device", "apple"}, DeviceIDs: []string{"appareil"}, AppleID: "apple-id"},
		otherUser: {DisplayName: "Autre", CreatedAt: created.Add(time.Hour)},
	}}
	return f
}

func TestExportDataNominal(t *testing.T) {
	f := exporting(t)
	// Mardi 11 h : une rencontre terminée (38 points), puis une rejetée.
	first := f.issue(player)
	f.complete(t, player, summaryJSON(first, ""))
	second := f.issue(player)
	f.complete(t, player, forged(second))
	// Plus de 24 h après : la cellule des deux premières est effacée ; une troisième est en cours.
	f.now = f.now.Add(25 * time.Hour)
	if _, _, err := f.Sweep(context.Background()); err != nil {
		t.Fatal(err)
	}
	third := f.issue(player)
	f.now = f.now.Add(time.Minute)
	commits := f.store.commits
	body, err := rpc.Call(context.Background(), f.HandleExportData, player, `{"champ_inconnu":1}`)
	want := `{"api_version":"1.0","exported_at":"2026-12-02T12:01:04Z",` +
		`"account":{"user_id":"` + player + `","display_name":"Pseudo","created_at":"2026-11-30T08:00:00Z","linked":["device","apple"],` +
		`"username":"genere","updated_at":"2026-11-30T09:00:00Z","device_ids":["appareil"],"apple_id":"apple-id"},` +
		`"profile":{"level":1,"xp":38,"unlocked_weapons":["PISTOL"],"best_streak":38,"total_kills":2,"excluded_from_leaderboards":false,` +
		`"streak":{"kills":0,"score":0,"groups":0,"loaned_weapons":[]}},` +
		`"encounters":[{"encounter_id":"` + first + `","issued_at":"2026-12-01T11:00:00Z","status":"completed","points":38,"seed":1,"wave":1,` +
		`"expires_at":"2026-12-01T12:00:00Z","completed_at":"2026-12-01T11:00:02Z","result":{"output":{"points":38,"xp_total":38,"level":1,` +
		`"streak_score":38,"multiplier":1.2,"unlocked":[]},"kills":2,"duration_ms":1167,"shots_fired":4,"damage_taken":38,"died":false,` +
		`"summary_sha256":"003d20b864c0b99e1b38ae169c623c11b620bbc74cd73dbec3185a2a950dd342"}},` +
		`{"encounter_id":"` + second + `","issued_at":"2026-12-01T11:00:02Z","status":"rejected","seed":1,"wave":1,"expires_at":"2026-12-01T12:00:02Z"},` +
		`{"encounter_id":"` + third + `","issued_at":"2026-12-02T12:00:04Z","status":"issued","cell":"` + sampleCell + `","seed":1,"wave":1,` +
		`"composition":{"robots":[{"robot_id":1,"type":"SOLDIER"},{"robot_id":2,"type":"SCOUT"}],"pickups":[]},"expires_at":"2026-12-02T13:00:04Z"}],` +
		`"plausibility_flags":[{"rule":"shots_fired","created_at":"2026-12-01T11:00:04Z",` +
		`"detail":{"detail":{"min_shots":4,"shots_fired":1},"encounter_id":"` + second + `"}}],"leaderboard_records":[],"storage_objects":[]}`
	if err != nil || body != want {
		t.Errorf("corps %s, %v\nattendu %s", body, err, want)
	}
	// C'est une lecture : rien n'est écrit, rien n'est projeté.
	if f.store.commits != commits || len(f.store.pending) != 0 {
		t.Errorf("l'export a écrit : %d transaction(s) validée(s), file %v", f.store.commits-commits, f.store.pending)
	}
	// La cellule effacée est absente, la cellule encore gardée n'apparaît qu'une fois.
	if strings.Count(body, sampleCell) != 1 || strings.Contains(body, `"cell":""`) {
		t.Errorf("cellules dans l'export : %s", body)
	}
}

// L'export d'un compte ne contient que ses données : ni les rencontres, ni les
// signalements, ni l'état d'un autre joueur.
func TestExportDataHoldsOnlyTheCallersData(t *testing.T) {
	f := exporting(t)
	mine := f.issue(player)
	f.complete(t, player, summaryJSON(mine, ""))
	theirs := f.issue(otherUser)
	f.complete(t, otherUser, forged(theirs))
	theirOpen := f.issue(otherUser)
	body, err := rpc.Call(context.Background(), f.HandleExportData, player, "")
	if err != nil || !strings.Contains(body, mine) || !strings.Contains(body, `"plausibility_flags":[]`) || !strings.Contains(body, `"xp":38`) {
		t.Errorf("export du premier joueur : %s, %v", body, err)
	}
	for _, foreign := range []string{theirs, theirOpen, otherUser, "Autre", `"rule":"shots_fired"`} {
		if strings.Contains(body, foreign) {
			t.Errorf("l'export du premier joueur contient %q, qui est à l'autre : %s", foreign, body)
		}
	}
	body, err = rpc.Call(context.Background(), f.HandleExportData, otherUser, "")
	if err != nil || !strings.Contains(body, theirs) || !strings.Contains(body, theirOpen) || strings.Contains(body, mine) || strings.Contains(body, player) ||
		!strings.Contains(body, `"linked":[]`) || !strings.Contains(body, `"xp":0`) {
		t.Errorf("export du second joueur : %s, %v", body, err)
	}
}

// Un compte qui n'a jamais joué : profil d'un compte neuf, listes vides, et l'export ne
// crée pas son état.
func TestExportDataOfAPlayerWithoutState(t *testing.T) {
	f := exporting(t)
	body, err := rpc.Call(context.Background(), f.HandleExportData, player, "{}")
	want := `"profile":{"level":1,"xp":0,"unlocked_weapons":["PISTOL"],"best_streak":0,"total_kills":0,"excluded_from_leaderboards":false,` +
		`"streak":{"kills":0,"score":0,"groups":0,"loaned_weapons":[]}},"encounters":[],"plausibility_flags":[],"leaderboard_records":[],"storage_objects":[]}`
	if err != nil || !strings.HasSuffix(body, want) || len(f.store.players) != 0 || f.store.commits != 0 {
		t.Errorf("corps %s, %v ; %d état(s) créé(s)", body, err, len(f.store.players))
	}
}

// Un test par code d'erreur commun à tous les RPC (docs/rpc.md), puis les pannes internes.
func TestExportDataErrors(t *testing.T) {
	f := exporting(t)
	for name, test := range map[string]struct{ userID, payload, want string }{
		"sans session":                  {"", `{}`, "UNAUTHENTICATED"},
		"autre version majeure":         {player, `{"api_version":"2.0"}`, "VERSION_MISMATCH"},
		"version mal formée":            {player, `{"api_version":"un"}`, "INVALID_ARGUMENT"},
		"entrée qui n'est pas un objet": {player, `[]`, "INVALID_ARGUMENT"},
	} {
		out, err := f.call(t, f.HandleExportData, test.userID, test.payload)
		if err != nil || code(out) != test.want || out["account"] != nil {
			t.Errorf("%s : %v, %v ; attendu %s", name, out, err, test.want)
		}
	}
	if out, err := f.call(t, f.HandleExportData, player, `{"api_version":"1.7"}`); err != nil || code(out) != "" {
		t.Errorf("même majeur, autre mineur : %v, %v", out, err)
	}
	f.store.fail["Export"] = errBoom
	if _, err := f.call(t, f.HandleExportData, player, ""); !errors.Is(err, errBoom) {
		t.Errorf("panne de la base : %v", err)
	}
	delete(f.store.fail, "Export")
	f.Accounts = fakeAccounts{fail: errBoom}
	if _, err := f.call(t, f.HandleExportData, player, ""); !errors.Is(err, errBoom) {
		t.Errorf("panne des comptes : %v", err)
	}
}
