//go:build integration

package itest

import (
	"encoding/json"
	"fmt"
	"net/http"
	"os"
	"strings"
	"testing"
	"time"
)

const sampleCell = "891f1d48a37ffff" // cellule d'exemple de docs/rpc.md

var (
	pg     *Postgres
	nakama *Nakama
)

// threatSalt est le sel de la menace du serveur de test : la valeur de développement de
// docker-compose.yml, que StartNakama lui passe (ADR 0013).
var threatSalt string

func TestMain(m *testing.M) {
	if !Enabled() {
		fmt.Println("SAUTÉ : tests de bout en bout contre Nakama (UNBOT_INTEGRATION=1 pour les lancer)")
		return
	}
	os.Exit(run(m))
}

func run(m *testing.M) int {
	fail := func(err error) int {
		fmt.Fprintln(os.Stderr, "ÉCHEC du harnais :", err)
		if nakama != nil {
			fmt.Fprintln(os.Stderr, nakama.Logs())
		}
		return 1
	}
	workDir, err := os.MkdirTemp("", "unbot-itest-")
	if err != nil {
		return fail(err)
	}
	defer func() { _ = os.RemoveAll(workDir) }()
	if threatSalt, err = ComposeDefault("UNBOT_THREAT_SALT"); err != nil {
		return fail(err)
	}
	modules, err := BuildModule(workDir)
	if err != nil {
		return fail(err)
	}
	if pg, err = StartPostgres("e2e"); err != nil {
		return fail(err)
	}
	defer pg.Stop()
	// Même ordre que docker-compose.yml : tables de Nakama, puis tables du jeu.
	if err := MigrateNakama(pg); err != nil {
		return fail(err)
	}
	if _, err := pg.ApplyMigrations(); err != nil {
		return fail(err)
	}
	// Lignes posées avant le démarrage : la purge lancée au chargement du module doit
	// supprimer la première (deux heures) et garder la seconde (cinq minutes). ADR 0013 :
	// cell_state n'est gardée qu'une heure.
	if _, err := pg.SQL(`INSERT INTO cell_state (cell, period_start, threat_level) VALUES
		('purge-vieille', now() - interval '2 hours', 1), ('purge-recente', now() - interval '5 minutes', 1)`); err != nil {
		return fail(err)
	}
	// Rencontres posées avant le démarrage, pour la tâche de rétention lancée au chargement :
	// 25 h (expirée, cellule effacée), 2 h (expirée, cellule gardée), 30 min (intacte).
	// Un joueur par rencontre (une seule « issued » à la fois), chacun en pleine série :
	// l'échéance est un abandon, qui termine la série.
	// Leurs comptes existent : la copie du profil dans le stockage Nakama en dépend.
	if _, err := pg.SQL(`INSERT INTO users (id, username)
		SELECT ('00000000-0000-4000-8000-0000000000a' || n)::uuid, 'retention-' || n FROM generate_series(1, 3) AS n;
		INSERT INTO player_state (user_id, xp, streak_kills, streak_score, streak_groups, loaned_weapons, best_streak)
		SELECT ('00000000-0000-4000-8000-0000000000a' || n)::uuid, 700, 9, 300, 2, '["SNIPER_RIFLE"]', 300 FROM generate_series(1, 3) AS n;
		INSERT INTO encounters (id, user_id, cell, seed, wave, composition, issued_at, expires_at)
		SELECT ('00000000-0000-4000-8000-00000000000' || n)::uuid, ('00000000-0000-4000-8000-0000000000a' || n)::uuid, '` + sampleCell + `',
			1, 1, '{}', now() - age, now() - age + interval '1 hour'
		FROM (VALUES (1, interval '25 hours'), (2, interval '2 hours'), (3, interval '30 minutes')) AS v(n, age)`); err != nil {
		return fail(err)
	}
	// Issue #275 : rencontre terminée il y a 25 h et les lignes de cell_state de sa période,
	// pour la tentative de jointure après la rétention lancée au chargement.
	if _, err := pg.SQL(`INSERT INTO users (id, username) VALUES ('` + joinUser + `', 'retention-jointure');
		INSERT INTO encounters (id, user_id, cell, seed, wave, composition, issued_at, expires_at, status, result, completed_at, cell_kills_applied)
		VALUES ('` + joinEncounter + `', '` + joinUser + `', 'jointure-cible', 1, 1, '{"robots":[]}', now() - interval '25 hours',
			now() - interval '24 hours', 'completed', '{"kills":4}', now() - interval '24 hours 50 minutes', 4);
		INSERT INTO cell_state (cell, period_start, threat_level, kills_in_period)
		SELECT cell, to_timestamp(floor(extract(epoch FROM now() - interval '24 hours 50 minutes') / 1800) * 1800), 3, kills
		FROM (VALUES ('jointure-cible', 4), ('jointure-autre', 7)) AS v(cell, kills)`); err != nil {
		return fail(err)
	}
	// ADR 0013, point 6 : comptes écrits avant les hooks, nettoyés au chargement du module.
	if _, err := pg.SQL(`INSERT INTO users (id, username, display_name, avatar_url, email) VALUES
		('00000000-0000-4000-8000-0000000000c1', 'ancien-1', 'Jean Dupont', 'https://exemple.fr/photo', 'jean@exemple.fr'),
		('00000000-0000-4000-8000-0000000000c2', 'ancien-2', '', NULL, NULL)`); err != nil {
		return fail(err)
	}
	nakama, err = StartNakama(pg, modules)
	if nakama != nil {
		defer nakama.Stop()
	}
	if err != nil {
		return fail(err)
	}
	code := m.Run()
	if code != 0 {
		fmt.Fprintln(os.Stderr, nakama.Logs())
	}
	return code
}

// call appelle un RPC et décode le corps rendu par le module.
func call(t *testing.T, session *Session, id, payload string) map[string]any {
	t.Helper()
	status, body, err := nakama.RPC(session, id, payload)
	if err != nil || status != http.StatusOK {
		t.Fatalf("%s(%s) : statut %d, %v, %s", id, payload, status, err, body)
	}
	var out map[string]any
	if err := json.Unmarshal([]byte(body), &out); err != nil {
		t.Fatalf("%s : corps illisible %q : %v", id, body, err)
	}
	return out
}

func login(t *testing.T, device string) *Session {
	t.Helper()
	session, err := nakama.Authenticate(fmt.Sprintf("unbot-itest-%s-%d", device, os.Getpid()))
	if err != nil {
		t.Fatal(err)
	}
	return session
}

func errorCode(out map[string]any) string {
	envelope, _ := out["error"].(map[string]any)
	code, _ := envelope["code"].(string)
	return code
}

func TestModuleLoadedAndPurgedAtStartup(t *testing.T) {
	logs := nakama.Logs()
	for _, want := range []string{"module Unbot chargé : API 1.0", "/nakama/data/balance", "Registered Go runtime RPC function invocation"} {
		if !strings.Contains(logs, want) {
			t.Errorf("journal de Nakama sans %q", want)
		}
	}
	remaining := func() error {
		rows, err := pg.SQL(`SELECT cell FROM cell_state WHERE cell LIKE 'purge-%'`)
		if err == nil && rows != "purge-recente" {
			err = fmt.Errorf("lignes restantes %q, attendu purge-recente seule", rows)
		}
		return err
	}
	if err := WaitFor(15*time.Second, remaining); err != nil {
		t.Error(err)
	}
	// Rétention des rencontres au chargement : expiration après une heure, cellule effacée après 24 h.
	swept := func() error {
		// Échéance constatée par la tâche : rencontre « expired », série et armes prêtées à
		// zéro, expérience et record gardés, copie du profil à jour. La troisième est intacte.
		rows, err := pg.SQL(`SELECT right(e.id::text, 1), e.status, e.cell IS NULL, p.xp, p.streak_kills, p.streak_groups, p.loaned_weapons, p.best_streak,
				s.value->'streak'->>'kills'
			FROM encounters e JOIN player_state p ON p.user_id = e.user_id
			LEFT JOIN storage s ON s.user_id = e.user_id AND s.collection = 'profile'
			WHERE e.user_id::text LIKE '00000000-0000-4000-8000-0000000000a_' ORDER BY e.id`)
		want := "1|expired|t|700|0|0|[]|300|0\n2|expired|f|700|0|0|[]|300|0\n3|issued|f|700|9|2|[\"SNIPER_RIFLE\"]|300|"
		if err == nil && rows != want {
			err = fmt.Errorf("rencontres posées avant le démarrage : %q, attendu %q", rows, want)
		}
		return err
	}
	if err := WaitFor(15*time.Second, swept); err != nil {
		t.Error(err)
	}
	if !strings.Contains(nakama.Logs(), "rétention des rencontres : 2 expirée(s), 2 cellule(s) effacée(s)") {
		t.Error("journal de Nakama sans le compte rendu de la rétention")
	}
}

func TestGetProfile(t *testing.T) {
	session := login(t, "profil")
	for range 2 { // création puis relecture : même réponse
		out := call(t, session, "rpc_get_profile", "")
		want := map[string]any{
			"api_version": "1.0", "user_id": session.UserID, "display_name": session.Username,
			"level": 1.0, "xp": 0.0, "xp_next_level": 300.0, "best_streak": 0.0, "total_kills": 0.0,
			"excluded_from_leaderboards": false,
		}
		for field, value := range want {
			if out[field] != value {
				t.Errorf("%s = %v, attendu %v", field, out[field], value)
			}
		}
		if weapons := fmt.Sprint(out["unlocked_weapons"]); weapons != "[PISTOL]" || len(out) != len(want)+1 {
			t.Errorf("armes %s, %d champs : %v", weapons, len(out), out)
		}
	}
	if session.Username == "" {
		t.Error("le compte n'a pas de nom d'utilisateur")
	}
	// Le profil stocké n'est pas lisible par le client, même par son propriétaire : l'API
	// de stockage est fermée (ADR 0013).
	ids := map[string]any{"object_ids": []map[string]string{{"collection": "profile", "key": "profile", "user_id": session.UserID}}}
	status, body, err := nakama.Do(http.MethodPost, "/v2/storage", session.bearer, ids)
	if err != nil || status != http.StatusForbidden || !strings.Contains(string(body), "API_DISABLED") {
		t.Errorf("lecture directe du stockage : statut %d, %v, %s ; attendu 403 API_DISABLED", status, err, body)
	}
	row, err := pg.SQL(`SELECT read, write, value->>'level' FROM storage WHERE collection = 'profile' AND user_id = '` + session.UserID + `'`)
	if err != nil || row != "0|0|1" {
		t.Errorf("objet de stockage : %q (%v), attendu permissions 0|0 et niveau 1", row, err)
	}
}

func TestCommonErrors(t *testing.T) {
	session := login(t, "erreurs")
	for id, payload := range map[string]string{"rpc_get_profile": `{"x":0}`, "rpc_enter_cell": `{"cell":"` + sampleCell + `"}`} {
		// Clé HTTP sans joueur : le module répond lui-même UNAUTHENTICATED.
		if code := errorCode(call(t, nil, id, payload)); code != "UNAUTHENTICATED" {
			t.Errorf("%s sans joueur : code %q", id, code)
		}
		if code := errorCode(call(t, session, id, `{"api_version":"2.0"}`)); code != "VERSION_MISMATCH" {
			t.Errorf("%s en version 2.0 : code %q", id, code)
		}
		if out := call(t, session, id, strings.Replace(payload, "}", `,"api_version":"1.9","inconnu":[1]}`, 1)); errorCode(out) != "" || out["api_version"] != "1.0" {
			t.Errorf("%s en version 1.9 avec un champ inconnu : %v", id, out)
		}
		// Sans aucune authentification, Nakama refuse avant d'appeler le module.
		status, body, err := nakama.Do(http.MethodPost, "/v2/rpc/"+id, "", payload)
		if err != nil || status != http.StatusUnauthorized {
			t.Errorf("%s sans authentification : statut %d, %v, %s", id, status, err, body)
		}
	}
	if code := errorCode(call(t, session, "rpc_get_profile", `[1,2]`)); code != "INVALID_ARGUMENT" {
		t.Errorf("rpc_get_profile avec un tableau : code %q", code)
	}
}

// Le profil est écrit par le serveur seul : l'API de stockage est fermée aux clients (ADR
// 0013), avant comme après la création du profil, et pour toute collection ; un objet posé
// hors du module n'est pas cru.
func TestProfileCannotBeForged(t *testing.T) {
	session := login(t, "faussaire")
	forged := map[string]any{"objects": []map[string]any{{
		"collection": "profile", "key": "profile", "value": `{"xp":130500,"level":30}`,
		"permission_read": 1, "permission_write": 1,
	}}}
	remove := map[string]any{"object_ids": []map[string]string{{"collection": "profile", "key": "profile"}}}
	row := func() string {
		t.Helper()
		out, err := pg.SQL(`SELECT read, write, value->>'xp' FROM storage WHERE collection = 'profile' AND user_id = '` + session.UserID + `'`)
		if err != nil {
			t.Fatal(err)
		}
		return out
	}
	attempt := func(when string) {
		t.Helper()
		for label, request := range map[string][2]any{"écriture": {"/v2/storage", forged}, "suppression": {"/v2/storage/delete", remove}} {
			status, body, err := nakama.Do(http.MethodPut, request[0].(string), session.bearer, request[1])
			if err != nil || status != http.StatusForbidden || !strings.Contains(string(body), "API_DISABLED") {
				t.Errorf("%s client %s : statut %d, %v, %s ; attendu 403", label, when, status, err, body)
			}
		}
	}
	attempt("avant la création du profil")
	if got := row(); got != "" {
		t.Fatalf("objet présent avant le premier rpc_get_profile : %q", got)
	}
	if out := call(t, session, "rpc_get_profile", ""); out["xp"] != 0.0 || out["level"] != 1.0 {
		t.Errorf("profil après la tentative : %v, attendu un profil neuf", out)
	}
	attempt("après la création du profil")
	if got := row(); got != "0|0|0" {
		t.Errorf("objet de profil : %q, attendu 0|0|0 (permissions serveur, xp 0)", got)
	}
	// Aucune autre collection n'est ouverte : un objet public y serait lu par les autres.
	notes := map[string]any{"objects": []map[string]any{{"collection": "notes", "key": "a", "value": `{"ok":true}`, "permission_read": 2}}}
	if status, body, err := nakama.Do(http.MethodPut, "/v2/storage", session.bearer, notes); err != nil || status != http.StatusForbidden || !strings.Contains(string(body), "API_DISABLED") {
		t.Errorf("écriture dans une collection libre : statut %d, %v, %s ; attendu 403 API_DISABLED", status, err, body)
	}
	if objects := sqlExec(t, `SELECT count(*) FROM storage WHERE user_id = '`+session.UserID+`' AND collection <> 'profile'`); objects != "0" {
		t.Errorf("%s objet(s) écrit(s) par le client hors du profil", objects)
	}

	// Objet posé directement en base avec les permissions d'un client, comme avant les hooks.
	victim := login(t, "objet-pose")
	if _, err := pg.SQL(`INSERT INTO storage (collection, key, user_id, value, version, read, write)
		VALUES ('profile', 'profile', '` + victim.UserID + `', '{"xp":130500,"level":30}', md5('faux'), 1, 1)`); err != nil {
		t.Fatal(err)
	}
	if out := call(t, victim, "rpc_get_profile", ""); out["xp"] != 0.0 || out["level"] != 1.0 || out["xp_next_level"] != 300.0 {
		t.Errorf("profil posé hors du module accepté : %v", out)
	}
	replaced, err := pg.SQL(`SELECT read, write, value->>'xp' FROM storage WHERE collection = 'profile' AND user_id = '` + victim.UserID + `'`)
	if err != nil || replaced != "0|0|0" || !strings.Contains(nakama.Logs(), "rejeté et recréé") {
		t.Errorf("objet après l'appel : %q (%v), attendu 0|0|0 et un avertissement au journal", replaced, err)
	}
}

// ADR 0013, point 6 : au chargement du module, les comptes existants perdent adresse et
// photo, et un pseudonyme vide prend le nom d'utilisateur.
func TestExistingAccountsScrubbedAtStartup(t *testing.T) {
	scrubbed := func() error {
		rows, err := pg.SQL(`SELECT concat_ws('|', username, display_name, COALESCE(avatar_url, '∅'), COALESCE(email, '∅')) FROM users
			WHERE id::text LIKE '00000000-0000-4000-8000-0000000000c_' ORDER BY id`)
		if want := "ancien-1|Jean Dupont|∅|∅\nancien-2|ancien-2|∅|∅"; err == nil && rows != want {
			err = fmt.Errorf("comptes anciens : %q, attendu %q", rows, want)
		}
		return err
	}
	if err := WaitFor(15*time.Second, scrubbed); err != nil {
		t.Error(err)
	}
}
