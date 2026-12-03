//go:build integration

package itest

import (
	"bytes"
	"encoding/json"
	"fmt"
	"reflect"
	"slices"
	"strings"
	"testing"
	"time"
)

// exportedTable dit où l'export rend les lignes du joueur d'une table : owner est la
// colonne qui porte le joueur, order l'ordre des lignes, list la liste de l'export qui les
// rend dans cet ordre (vide : un seul objet, l'export entier). columns donne pour chaque
// colonne son chemin dans l'objet (points entre les champs), « = » pour le joueur, « ∈ »
// pour une valeur rendue dans une liste (chemin après le signe), « 0 » suivi de la raison
// pour une colonne non rendue qui doit rester vide ou à sa valeur par défaut, « - » suivi
// de la raison pour une colonne non rendue ; secret (ADR 0013) pour un secret de
// connexion, dont la valeur ne doit figurer nulle part dans l'export. Une colonne absente
// d'ici fait échouer le test : toute colonne ajoutée doit être exportée ou justifiée.
type exportedTable struct {
	owner, order, list string
	columns            map[string]string
}

const notUsed = "0 le jeu ne l'enregistre pas (API fermée ou hook)"

// secret justifie une colonne qui ouvrirait une session sur le compte (ADR 0013).
const secret = "- secret de connexion, non rendu"

// displayName est le chemin du pseudonyme, qui vaut le nom d'utilisateur quand la colonne
// est vide (docs/rpc.md).
const displayName = "account.display_name"

var exportedTables = map[string]exportedTable{
	"player_state": {"user_id", "user_id", "", map[string]string{
		"user_id": "=", "xp": "profile.xp", "streak_kills": "profile.streak.kills", "streak_score": "profile.streak.score",
		"streak_groups": "profile.streak.groups", "loaned_weapons": "profile.streak.loaned_weapons", "best_streak": "profile.best_streak",
		"total_kills": "profile.total_kills", "excluded_from_leaderboards": "profile.excluded_from_leaderboards",
		"created_at": "profile.created_at", "updated_at": "profile.updated_at",
		"streak_unranked":  "- rendue par profile.streak.unranked quand elle est vraie (ADR 0016)",
		"best_streak_gain": "- part de best_streak due à la série en cours, déduite des streak_score des rencontres exportées",
	}},
	"encounters": {"user_id", "issued_at, id", "encounters", map[string]string{
		"id": "encounter_id", "user_id": "=", "match_id": "match_id", "cell": "cell", "seed": "seed", "wave": "wave",
		"composition": "composition", "issued_at": "issued_at", "expires_at": "expires_at", "status": "status", "result": "result",
		"completed_at": "completed_at", "cell_kills_applied": "cell_kills_applied", "device_tier": "device_tier",
	}},
	"plausibility_flags": {"user_id", "created_at, id", "plausibility_flags", map[string]string{
		"id": "- numéro de ligne interne, sans donnée", "user_id": "=", "rule": "rule", "detail": "detail", "created_at": "created_at",
	}},
	"users": {"id", "id", "", map[string]string{
		"id": "=", "username": "account.username", "create_time": "account.created_at", "display_name": displayName,
		"wallet": notUsed, "update_time": "account.updated_at", "apple_id": secret, "google_id": secret,
		"avatar_url": notUsed, "lang_tag": "0 « en », valeur par défaut de Nakama : le joueur ne la change pas", "location": notUsed,
		"timezone": notUsed, "metadata": notUsed, "email": notUsed, "password": secret, "facebook_id": notUsed,
		"facebook_instant_game_id": notUsed, "gamecenter_id": notUsed, "steam_id": notUsed, "custom_id": notUsed,
		"edge_count": notUsed, "verify_time": "0 date de Nakama sans objet (epoch)", "disable_time": "0 date de bannissement (epoch : jamais)",
	}},
	"user_device": {"user_id", "id", "", map[string]string{
		"id": secret, "user_id": "=", "preferences": notUsed, "provider": notUsed, "push_token_android": notUsed,
		"push_token_ios": notUsed, "push_token_amazon": notUsed, "push_token_huawei": notUsed, "push_token_web": notUsed,
	}},
	"leaderboard_record": {"owner_id", "leaderboard_id, expiry_time", "leaderboard_records", map[string]string{
		"leaderboard_id": "leaderboard_id", "owner_id": "=", "username": "username", "score": "score", "subscore": "subscore",
		"num_score": "num_score", "max_num_score": "max_num_score", "metadata": "metadata", "create_time": "created_at",
		"update_time": "updated_at", "expiry_time": "expires_at",
	}},
	"storage": {"user_id", "collection, key", "storage_objects", map[string]string{
		"collection": "collection", "key": "key", "user_id": "=", "value": "value", "read": "permission_read", "write": "permission_write",
		"version": "- empreinte (MD5) de la valeur, calculée par Nakama", "create_time": "created_at", "update_time": "updated_at",
	}},
}

// Tables qui portent un joueur et ne sont pas exportées.
var unexportedTables = map[string]string{
	"derived_pending": "file interne des projections à recalculer (classements, copie du profil), vidée en quelques secondes",
}

// decodeJSON lit un JSON en gardant les nombres tels quels (graines sur 63 bits).
func decodeJSON(t *testing.T, data string) any {
	t.Helper()
	decoder := json.NewDecoder(bytes.NewReader([]byte(data)))
	decoder.UseNumber()
	var out any
	if err := decoder.Decode(&out); err != nil {
		t.Fatalf("JSON illisible %q : %v", data, err)
	}
	return out
}

// at suit un chemin « a.b.c » dans un objet JSON ; found est faux s'il manque.
func at(value any, path string) (any, bool) {
	for _, key := range strings.Split(path, ".") {
		object, ok := value.(map[string]any)
		if !ok {
			return nil, false
		}
		if value, ok = object[key]; !ok {
			return nil, false
		}
	}
	return value, true
}

// empty dit si une colonne non rendue est vide ou à une valeur par défaut de Nakama.
func empty(value any) bool {
	switch v := value.(type) {
	case nil:
		return true
	case string:
		return v == "" || v == "en" || v == "{}" || strings.HasPrefix(v, "1970-01-01T00:00:00")
	case json.Number:
		return v == "0"
	case map[string]any:
		return len(v) == 0
	}
	return false
}

// sameValue compare une colonne lue par row_to_json à sa valeur exportée. NULL et l'objet
// vide (composition effacée) sont absents de l'export, comme l'échéance « epoch » d'une
// ligne de classement ; les dates sont comparées à la seconde (RFC 3339 sans fraction).
func sameValue(column any, exported any, found bool) bool {
	if column == nil || reflect.DeepEqual(column, map[string]any{}) {
		return !found || exported == nil
	}
	if text, ok := column.(string); ok {
		if stamp, err := time.Parse("2006-01-02T15:04:05.999999Z07:00", text); err == nil {
			if stamp.Unix() == 0 {
				return !found
			}
			out, _ := exported.(string)
			parsed, err := time.Parse(time.RFC3339, out)
			return err == nil && strings.HasSuffix(out, "Z") && parsed.Equal(stamp.Truncate(time.Second))
		}
	}
	return found && reflect.DeepEqual(column, exported)
}

// Issue #273 : l'export rend chaque colonne de chaque ligne du joueur, relue en base par
// row_to_json, dans les tables du jeu et dans celles de Nakama, sauf celles que
// exportedTables justifie ; aucun secret de connexion n'y figure (ADR 0013), seul leur
// nombre (device_count). Toute autre table dont une ligne nomme le joueur, dans
// n'importe quelle colonne, doit être vide pour lui.
func TestExportMatchesEveryRowEndToEnd(t *testing.T) {
	awayFromBoundary()
	members := crowd(t, "export-lignes", 1)
	playAll(t, members, encounterCell(t, cellExportRows))
	me := members[0]
	// Une rencontre dont la cellule et la composition ont été effacées, comme après 24 h.
	sqlExec(t, `UPDATE encounters SET cell = NULL, composition = '{}' WHERE status = 'completed' AND user_id = '`+me.session.UserID+`'`)
	_, body, err := nakama.RPC(me.session, "rpc_export_data", "")
	if err != nil {
		t.Fatal(err)
	}
	export := decodeJSON(t, body)
	for table, spec := range exportedTables {
		rows := decodeJSON(t, sqlExec(t, fmt.Sprintf(`SELECT COALESCE(json_agg(row_to_json(t) ORDER BY %s), '[]') FROM %s t WHERE %s = '%s'`,
			spec.order, table, spec.owner, me.session.UserID))).([]any)
		targets := []any{export}
		if spec.list != "" {
			items, _ := at(export, spec.list)
			targets, _ = items.([]any)
		}
		if len(rows) == 0 || (spec.list != "" && len(rows) != len(targets)) {
			t.Errorf("%s : %d ligne(s) du joueur en base, %d dans l'export", table, len(rows), len(targets))
			continue
		}
		for i, row := range rows {
			target := targets[min(i, len(targets)-1)]
			for column, value := range row.(map[string]any) {
				path, known := spec.columns[column]
				exported, found := at(target, strings.TrimPrefix(path, "∈ "))
				list, _ := exported.([]any)
				switch {
				case !known:
					t.Errorf("%s.%s : colonne ni exportée ni justifiée", table, column)
				case path == "=":
					if value != me.session.UserID {
						t.Errorf("%s.%s = %v : ligne d'un autre joueur", table, column, value)
					}
				case path == displayName:
					name, _ := row.(map[string]any)["username"].(string)
					if value != nil && value != "" {
						name, _ = value.(string)
					}
					if exported != name {
						t.Errorf("%s.%s = %v : %v dans l'export, attendu %q", table, column, value, exported, name)
					}
				case path == secret:
					if text, _ := value.(string); text != "" && strings.Contains(body, text) {
						t.Errorf("%s.%s : secret de connexion dans l'export", table, column)
					}
				case strings.HasPrefix(path, "- "):
				case strings.HasPrefix(path, "0 "):
					if !empty(value) {
						t.Errorf("%s.%s = %v : non exportée, elle devrait être vide (%s)", table, column, value, path)
					}
				case strings.HasPrefix(path, "∈ "):
					if !slices.Contains(list, value) {
						t.Errorf("%s.%s = %v : absent de %s", table, column, value, path)
					}
				case !sameValue(value, exported, found):
					t.Errorf("%s.%s, ligne %d : %v en base, %v (%v) dans l'export", table, column, i, value, exported, found)
				}
			}
		}
	}
	devices := sqlExec(t, `SELECT count(*) FROM user_device WHERE user_id = '`+me.session.UserID+`'`)
	if count, _ := at(export, "account.device_count"); count != json.Number(devices) || devices != "1" {
		t.Errorf("account.device_count : %v, attendu %s (un appareil)", count, devices)
	}
	// Toute autre table n'a aucune ligne qui nomme le joueur, dans quelque colonne que ce
	// soit : chaque ligne est relue en texte par row_to_json.
	tables := sqlExec(t, `SELECT string_agg(table_name, ' ') FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'`)
	swept := 0
	for _, table := range strings.Fields(tables) {
		if _, exported := exportedTables[table]; exported || unexportedTables[table] != "" {
			continue
		}
		swept++
		if n := sqlExec(t, fmt.Sprintf(`SELECT count(*) FROM %s t WHERE strpos(row_to_json(t)::text, '%s') > 0`, table, me.session.UserID)); n != "0" {
			t.Errorf("%s : %s ligne(s) qui nomment le joueur, ni exportées ni justifiées", table, n)
		}
	}
	if swept < 10 {
		t.Errorf("%d table(s) balayée(s) seulement : %s", swept, tables)
	}
}
