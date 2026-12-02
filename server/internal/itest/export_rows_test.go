//go:build integration

package itest

import (
	"bytes"
	"encoding/json"
	"fmt"
	"reflect"
	"strings"
	"testing"
	"time"
)

// exportedColumns dit, pour chaque table du jeu qui porte un joueur, où l'export rend
// chaque colonne d'une de ses lignes : chemin dans l'export (points entre les champs),
// « = » pour l'identifiant du joueur, ou « - » suivi de la raison pour laquelle elle
// n'est pas rendue. Une colonne absente d'ici fait échouer le test : toute colonne ajoutée
// doit être exportée ou justifiée.
var exportedColumns = map[string]map[string]string{
	"player_state": {
		"user_id": "=", "xp": "profile.xp", "streak_kills": "profile.streak.kills", "streak_score": "profile.streak.score",
		"streak_groups": "profile.streak.groups", "loaned_weapons": "profile.streak.loaned_weapons", "best_streak": "profile.best_streak",
		"total_kills": "profile.total_kills", "excluded_from_leaderboards": "profile.excluded_from_leaderboards",
		"created_at": "profile.created_at", "updated_at": "profile.updated_at",
	},
	"encounters": {
		"id": "encounter_id", "user_id": "=", "match_id": "match_id", "cell": "cell", "seed": "seed", "wave": "wave",
		"composition": "composition", "issued_at": "issued_at", "expires_at": "expires_at", "status": "status", "result": "result",
		"completed_at": "completed_at", "cell_kills_applied": "cell_kills_applied",
	},
	"plausibility_flags": {
		"id": "- numéro de ligne interne, sans donnée", "user_id": "=", "rule": "rule", "detail": "detail", "created_at": "created_at",
	},
}

// Tables du jeu qui portent un joueur et ne sont pas exportées.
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

// sameValue compare une colonne lue par row_to_json à sa valeur exportée. NULL et l'objet
// vide (composition effacée) sont absents de l'export ; les dates sont comparées à la
// seconde, l'export étant en RFC 3339 sans fraction.
func sameValue(column any, exported any, found bool) bool {
	if column == nil || reflect.DeepEqual(column, map[string]any{}) {
		return !found || exported == nil
	}
	if text, ok := column.(string); ok {
		if stamp, err := time.Parse("2006-01-02T15:04:05.999999Z07:00", text); err == nil {
			out, _ := exported.(string)
			parsed, err := time.Parse(time.RFC3339, out)
			return err == nil && strings.HasSuffix(out, "Z") && parsed.Equal(stamp.Truncate(time.Second))
		}
	}
	return found && reflect.DeepEqual(column, exported)
}

// Issue #273 : l'export rend chaque colonne de chaque ligne du joueur dans les tables du
// jeu, relue en base par row_to_json, sauf celles que exportedColumns justifie.
func TestExportMatchesEveryGameRowEndToEnd(t *testing.T) {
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
	for table, reason := range unexportedTables {
		if reason == "" {
			t.Errorf("%s : raison manquante", table)
		}
	}
	for table, columns := range exportedColumns {
		rows := decodeJSON(t, sqlExec(t, fmt.Sprintf(`SELECT COALESCE(json_agg(row_to_json(t) ORDER BY %s), '[]') FROM %s t WHERE user_id = '%s'`,
			map[string]string{"player_state": "user_id", "encounters": "issued_at, id", "plausibility_flags": "created_at, id"}[table], table, me.session.UserID))).([]any)
		// La ligne correspondante de l'export : le profil, ou l'élément de même rang de la liste.
		targets := []any{export}
		if table != "player_state" {
			items, _ := at(export, table)
			targets, _ = items.([]any)
		}
		if len(rows) == 0 || len(rows) != len(targets) {
			t.Errorf("%s : %d ligne(s) du joueur en base, %d dans l'export", table, len(rows), len(targets))
			continue
		}
		for i, row := range rows {
			target := targets[i]
			for column, value := range row.(map[string]any) {
				path, known := columns[column]
				switch {
				case !known:
					t.Errorf("%s.%s : colonne ni exportée ni justifiée", table, column)
				case path == "=":
					if value != me.session.UserID {
						t.Errorf("%s.%s = %v : ligne d'un autre joueur", table, column, value)
					}
				case strings.HasPrefix(path, "- "):
				default:
					exported, found := at(target, path)
					if !sameValue(value, exported, found) {
						t.Errorf("%s.%s, ligne %d : %v en base, %v (%v) dans l'export", table, column, i, value, exported, found)
					}
				}
			}
		}
	}
}
