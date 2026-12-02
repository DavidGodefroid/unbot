//go:build integration

package itest

import (
	"encoding/base64"
	"encoding/json"
	"fmt"
	"net/http"
	"os"
	"strings"
	"testing"
)

// accountNames lit le nom d'utilisateur et le pseudonyme du compte par GET /v2/account.
func accountNames(t *testing.T, session *Session) (username, displayName string) {
	t.Helper()
	status, body, err := nakama.Do(http.MethodGet, "/v2/account", session.bearer, nil)
	var account struct {
		User struct {
			Username    string `json:"username"`
			DisplayName string `json:"display_name"`
		} `json:"user"`
	}
	if err := expectOK("lecture du compte", status, body, err); err != nil {
		t.Fatal(err)
	}
	if err := json.Unmarshal(body, &account); err != nil {
		t.Fatal(err)
	}
	return account.User.Username, account.User.DisplayName
}

// Issue #277 : PUT /v2/account ne change que le pseudonyme, filtré (longueur, caractères,
// termes interdits) et enregistré normalisé ; le reste du compte n'est pas modifiable.
func TestPseudonymFilterEndToEnd(t *testing.T) {
	session := login(t, "pseudonyme")
	update := func(body map[string]any) (int, string) {
		t.Helper()
		status, data, err := nakama.Do(http.MethodPut, "/v2/account", session.bearer, body)
		if err != nil {
			t.Fatal(err)
		}
		return status, string(data)
	}
	if status, body := update(map[string]any{"display_name": "  Zoé  la Rouge "}); status != http.StatusOK {
		t.Fatalf("pseudonyme admis : statut %d, %s", status, body)
	}
	if _, name := accountNames(t, session); name != "Zoé la Rouge" {
		t.Errorf("pseudonyme enregistré %q, attendu « Zoé la Rouge »", name)
	}
	if out := call(t, session, "rpc_get_profile", ""); out["display_name"] != "Zoé la Rouge" {
		t.Errorf("rpc_get_profile : %v", out["display_name"])
	}
	for _, c := range []struct {
		body map[string]any
		want string
	}{
		{map[string]any{"display_name": "Gros C0nnard"}, "PSEUDONYM_FORBIDDEN"},
		{map[string]any{"display_name": "a.d.m.i.n"}, "PSEUDONYM_FORBIDDEN"},
		{map[string]any{"display_name": "ab"}, "PSEUDONYM_LENGTH"},
		{map[string]any{"display_name": strings.Repeat("x", 21)}, "PSEUDONYM_LENGTH"},
		{map[string]any{"display_name": "Robot🤖"}, "PSEUDONYM_CHARACTERS"},
		{map[string]any{"display_name": "Админ"}, "PSEUDONYM_CHARACTERS"},
		// ADR 0013, point 5 : homoglyphes latins, noms réservés collés, répétitions.
		{map[string]any{"display_name": "ＡＤＭＩＮ"}, "PSEUDONYM_CHARACTERS"},
		{map[string]any{"display_name": "Hıtler"}, "PSEUDONYM_CHARACTERS"},
		{map[string]any{"display_name": "TheAdmin"}, "PSEUDONYM_FORBIDDEN"},
		{map[string]any{"display_name": "niggger"}, "PSEUDONYM_FORBIDDEN"},
		{map[string]any{"username": "connard"}, "ACCOUNT_FIELD_READ_ONLY"},
		{map[string]any{"display_name": "Pseudo", "avatar_url": "https://exemple.fr/a.png"}, "ACCOUNT_FIELD_READ_ONLY"},
		{map[string]any{"location": "Paris"}, "ACCOUNT_FIELD_READ_ONLY"},
		{map[string]any{"timezone": "Europe/Paris"}, "ACCOUNT_FIELD_READ_ONLY"},
		{map[string]any{"lang_tag": "fr"}, "ACCOUNT_FIELD_READ_ONLY"},
	} {
		if status, body := update(c.body); status != http.StatusBadRequest || !strings.Contains(body, c.want) {
			t.Errorf("%v : statut %d, %s ; attendu 400 %s", c.body, status, body, c.want)
		}
	}
	username, name := accountNames(t, session)
	if name != "Zoé la Rouge" {
		t.Errorf("pseudonyme après les refus : %q", name)
	}
	row := sqlExec(t, `SELECT concat_ws('|', avatar_url, location, timezone) FROM users WHERE id = '`+session.UserID+`'`)
	if row != "" {
		t.Errorf("champs refusés écrits quand même : %q", row)
	}
	// Un champ envoyé vide est ignoré (docs/rpc.md) : lang_tag vide rendait 500 (Nakama
	// écrivait NULL dans une colonne NOT NULL), et le pseudonyme reste celui choisi.
	for _, body := range []map[string]any{{"lang_tag": ""}, {"display_name": ""}, {"username": "", "avatar_url": "", "location": "", "timezone": ""}, {}} {
		if status, data := update(body); status != http.StatusOK {
			t.Errorf("%v : statut %d, %s ; attendu 200, champs vides ignorés", body, status, data)
		}
	}
	if again, name := accountNames(t, session); name != "Zoé la Rouge" || again != username {
		t.Errorf("compte après les champs vides : %q, %q", again, name)
	}
	if lang := sqlExec(t, `SELECT lang_tag FROM users WHERE id = '`+session.UserID+`'`); lang != "en" {
		t.Errorf("lang_tag : %q, attendu en", lang)
	}
}

// Issue #277 : le nom d'utilisateur s'affiche aux classements tant qu'il n'y a pas de
// pseudonyme ; un client ne le choisit pas à la création du compte.
func TestDeviceAuthenticationIgnoresTheUsernameEndToEnd(t *testing.T) {
	basic := "Basic " + base64.StdEncoding.EncodeToString([]byte(serverKey+":"))
	device := fmt.Sprintf("unbot-itest-nom-choisi-%d", os.Getpid())
	status, body, err := nakama.Do(http.MethodPost, "/v2/account/authenticate/device?create=true&username=Connard", basic, map[string]string{"id": device})
	if err := expectOK("authentification", status, body, err); err != nil {
		t.Fatal(err)
	}
	session, err := nakama.Authenticate(device)
	if err != nil {
		t.Fatal(err)
	}
	username, name := accountNames(t, session)
	if strings.EqualFold(username, "Connard") || username == "" {
		t.Errorf("nom d'utilisateur %q : celui demandé par le client a été gardé", username)
	}
	// Issue #423 : dès la création, le pseudonyme vaut le nom d'utilisateur.
	if name != username {
		t.Errorf("pseudonyme du compte créé : %q, attendu %q", name, username)
	}
	// Une simple connexion ne le touche pas.
	if status, body := updateDisplayName(t, session, "Zoé"); status != http.StatusOK {
		t.Fatalf("choix du pseudonyme : %d, %s", status, body)
	}
	if again, err := nakama.Authenticate(device); err != nil {
		t.Fatal(err)
	} else if _, name := accountNames(t, again); name != "Zoé" {
		t.Errorf("pseudonyme après une nouvelle connexion : %q", name)
	}
}

func updateDisplayName(t *testing.T, session *Session, name string) (int, string) {
	t.Helper()
	status, data, err := nakama.Do(http.MethodPut, "/v2/account", session.bearer, map[string]any{"display_name": name})
	if err != nil {
		t.Fatal(err)
	}
	return status, string(data)
}
