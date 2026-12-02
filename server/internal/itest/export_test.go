//go:build integration

package itest

import (
	"encoding/base64"
	"encoding/json"
	"net/http"
	"strings"
	"testing"
	"time"
)

// exported est la sortie de rpc_export_data (docs/rpc.md).
type exported struct {
	APIVersion string `json:"api_version"`
	ExportedAt string `json:"exported_at"`
	Account    struct {
		UserID      string   `json:"user_id"`
		DisplayName string   `json:"display_name"`
		CreatedAt   string   `json:"created_at"`
		Linked      []string `json:"linked"`
	} `json:"account"`
	Profile struct {
		Level           int      `json:"level"`
		XP              int      `json:"xp"`
		UnlockedWeapons []string `json:"unlocked_weapons"`
		BestStreak      int      `json:"best_streak"`
		TotalKills      int      `json:"total_kills"`
		Excluded        *bool    `json:"excluded_from_leaderboards"`
	} `json:"profile"`
	Encounters []struct {
		EncounterID string  `json:"encounter_id"`
		IssuedAt    string  `json:"issued_at"`
		Status      string  `json:"status"`
		Cell        *string `json:"cell"`
		Points      *int    `json:"points"`
	} `json:"encounters"`
	Flags []struct {
		Rule      string `json:"rule"`
		CreatedAt string `json:"created_at"`
	} `json:"plausibility_flags"`
}

// rpc_export_data de bout en bout : tout ce que le serveur détient sur le joueur, et sur
// lui seul. La cellule effacée est absente, l'identifiant d'appareil n'est jamais rendu.
func TestExportDataEndToEnd(t *testing.T) {
	awayFromBoundary()
	cell := encounterCell(t, cellExport)
	members := crowd(t, "export", 2)
	playAll(t, members, cell)
	me, other := members[0], members[1]
	// La cellule de la rencontre terminée est effacée, comme le fait la rétention après 24 h.
	sqlExec(t, `UPDATE encounters SET cell = NULL, composition = '{}' WHERE status = 'completed' AND user_id = '`+me.session.UserID+`'`)
	before := time.Now().UTC().Add(-time.Second)
	status, body, err := nakama.RPC(me.session, "rpc_export_data", "")
	if err != nil || status != http.StatusOK {
		t.Fatalf("rpc_export_data : statut %d, %v, %s", status, err, body)
	}
	var out exported
	if err := json.Unmarshal([]byte(body), &out); err != nil {
		t.Fatalf("corps illisible %q : %v", body, err)
	}
	recent := func(stamp string) bool {
		at, err := time.Parse(time.RFC3339, stamp)
		return err == nil && strings.HasSuffix(stamp, "Z") && at.After(before.Add(-30*time.Minute)) && !at.After(time.Now().Add(time.Second))
	}
	if out.APIVersion != "1.0" || !recent(out.ExportedAt) || out.Account.UserID != me.session.UserID || out.Account.DisplayName != me.session.Username ||
		!recent(out.Account.CreatedAt) || len(out.Account.Linked) != 1 || out.Account.Linked[0] != "device" {
		t.Errorf("compte exporté : %+v (exporté à %s)", out.Account, out.ExportedAt)
	}
	if out.Profile.XP != me.total || out.Profile.Level != 1 || out.Profile.BestStreak != me.total || out.Profile.TotalKills == 0 ||
		len(out.Profile.UnlockedWeapons) != 1 || out.Profile.Excluded == nil || *out.Profile.Excluded {
		t.Errorf("profil exporté : %+v, attendu %d points", out.Profile, me.total)
	}
	// Trois rencontres, de la plus ancienne à la plus récente : terminée (cellule effacée,
	// points), rejetée et en cours (cellule gardée, pas de points).
	if len(out.Encounters) != 3 {
		t.Fatalf("rencontres exportées : %s", body)
	}
	done, rejected, open := out.Encounters[0], out.Encounters[1], out.Encounters[2]
	if done.Status != "completed" || done.Cell != nil || done.Points == nil || *done.Points != me.total || !recent(done.IssuedAt) {
		t.Errorf("rencontre terminée : %s", body)
	}
	if rejected.Status != "rejected" || rejected.Cell == nil || *rejected.Cell != cell || rejected.Points != nil {
		t.Errorf("rencontre rejetée : %s", body)
	}
	if open.Status != "issued" || open.EncounterID != me.e.id || open.Cell == nil || *open.Cell != cell || open.Points != nil {
		t.Errorf("rencontre en cours : %s", body)
	}
	if len(out.Flags) != 1 || out.Flags[0].Rule != "shots_fired" || !recent(out.Flags[0].CreatedAt) {
		t.Errorf("signalements exportés : %s", body)
	}
	// Rien de l'autre joueur, et aucun secret de connexion (ADR 0013) : ni identifiant
	// d'appareil, ni identifiant Apple ou Google, ni mot de passe. La graine et le détail des
	// signalements sont rendus (issue #273).
	for label, secret := range map[string]string{
		"l'identifiant d'appareil": me.device, `un champ "device_ids"`: `"device_ids"`, `un champ "apple_id"`: `"apple_id"`,
		`un champ "google_id"`: `"google_id"`, "un mot de passe": `"password"`,
		"l'identifiant de l'autre joueur": other.session.UserID, "l'appareil de l'autre joueur": other.device,
		"la rencontre de l'autre joueur": other.e.id, "le nom de l'autre joueur": other.session.Username,
	} {
		if strings.Contains(body, secret) {
			t.Errorf("l'export contient %s : %s", label, body)
		}
	}
	if strings.Count(body, `"seed":`) != 3 || !strings.Contains(body, `"detail":{`) || !strings.Contains(body, `"linked":["device"],"device_count":1}`) {
		t.Errorf("graines, détail des signalements et moyens de connexion dans l'export : %s", body)
	}
	// Preuve : aucune valeur de l'export, prise comme identifiant d'appareil avec la clé
	// publique du serveur, ne rouvre une session. L'identifiant du joueur, lui, l'ouvre.
	for _, value := range exportStrings(t, body) {
		if status, _, _ := nakama.Do(http.MethodPost, "/v2/account/authenticate/device?create=false", basicServerKey(), map[string]string{"id": value}); status == http.StatusOK {
			t.Errorf("la valeur exportée %q ouvre une session par identifiant d'appareil", value)
		}
	}
	if status, _, _ := nakama.Do(http.MethodPost, "/v2/account/authenticate/device?create=false", basicServerKey(), map[string]string{"id": me.device}); status != http.StatusOK {
		t.Errorf("l'identifiant d'appareil du joueur n'ouvre pas de session (statut %d) : la preuve ci-dessus ne prouve rien", status)
	}
	if strings.Count(body, `"cell"`) != 2 || strings.Contains(body, `"cell":""`) || strings.Contains(body, `"cell":null`) {
		t.Errorf("cellules dans l'export : %s", body)
	}
	// L'export de l'autre joueur ne porte que ses propres rencontres.
	theirs := call(t, other.session, "rpc_export_data", `{"api_version":"1.4","inconnu":true}`)
	raw, _ := json.Marshal(theirs)
	if errorCode(theirs) != "" || !strings.Contains(string(raw), other.e.id) || strings.Contains(string(raw), me.session.UserID) || strings.Contains(string(raw), me.e.id) {
		t.Errorf("export de l'autre joueur : %s", raw)
	}
	// L'export est une lecture : il ne crée pas l'état d'un compte qui n'a jamais joué.
	fresh := login(t, "export-neuf")
	if out := call(t, fresh, "rpc_export_data", ""); errorCode(out) != "" || len(out["encounters"].([]any)) != 0 {
		t.Errorf("export d'un compte neuf : %v", out)
	}
	if rows := sqlExec(t, `SELECT count(*) FROM player_state WHERE user_id = '`+fresh.UserID+`'`); rows != "0" {
		t.Errorf("l'export a créé %s état(s) de joueur", rows)
	}
}

// Un test par code d'erreur commun à tous les RPC, pour rpc_export_data.
func TestExportDataCommonErrorsEndToEnd(t *testing.T) {
	session := login(t, "export-erreurs")
	// Clé HTTP sans joueur : le module répond lui-même UNAUTHENTICATED.
	if code := errorCode(call(t, nil, "rpc_export_data", `{}`)); code != "UNAUTHENTICATED" {
		t.Errorf("sans joueur : code %q", code)
	}
	if code := errorCode(call(t, session, "rpc_export_data", `{"api_version":"2.0"}`)); code != "VERSION_MISMATCH" {
		t.Errorf("en version 2.0 : code %q", code)
	}
	for _, payload := range []string{`{"api_version":"deux"}`, `[1,2]`} {
		if code := errorCode(call(t, session, "rpc_export_data", payload)); code != "INVALID_ARGUMENT" {
			t.Errorf("entrée %s : code %q", payload, code)
		}
	}
	// Sans aucune authentification, Nakama refuse avant d'appeler le module.
	if status, body, err := nakama.Do(http.MethodPost, "/v2/rpc/rpc_export_data", "", `{}`); err != nil || status != http.StatusUnauthorized {
		t.Errorf("sans authentification : statut %d, %v, %s", status, err, body)
	}
}

// exportStrings rend toutes les chaînes d'un export (clés et valeurs, à toute profondeur).
func exportStrings(t *testing.T, body string) []string {
	t.Helper()
	var out []string
	var walk func(any)
	walk = func(value any) {
		switch v := value.(type) {
		case string:
			out = append(out, v)
		case []any:
			for _, item := range v {
				walk(item)
			}
		case map[string]any:
			for key, item := range v {
				out = append(out, key)
				walk(item)
			}
		}
	}
	walk(decodeJSON(t, body))
	return out
}

// basicServerKey est l'en-tête d'authentification d'un client qui n'a que la clé publique
// du serveur, comme celui qui aurait un fichier d'export.
func basicServerKey() string {
	return "Basic " + base64.StdEncoding.EncodeToString([]byte(serverKey+":"))
}
