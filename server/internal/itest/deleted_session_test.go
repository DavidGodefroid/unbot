//go:build integration

package itest

import (
	"encoding/json"
	"fmt"
	"net/http"
	"sort"
	"strings"
	"sync"
	"testing"
	"time"
)

// afterDeletionCalls sont les RPC qu'un client appelle encore avec la session d'un compte
// qu'il vient de supprimer, et leur entrée.
var afterDeletionCalls = []struct{ id, payload string }{
	{"rpc_request_encounter", smallRoom},
	{"rpc_complete_encounter", ""}, // résumé honnête de la rencontre en cours, posé par l'appelant
	{"rpc_get_profile", ""},
	{"rpc_export_data", ""},
	{"rpc_get_leaderboard", `{"kind":"WEEKLY"}`},
	{"rpc_enter_cell", `{"cell":"` + sampleCell + `"}`},
}

// verdict classe la réponse d'un RPC appelé avec la session d'un compte supprimé :
// « 401 » (Nakama refuse la session), « UNAUTHENTICATED » (le module refuse le compte),
// « panne » (statut 500) ou « accepté » (toute autre réponse : le module a servi un compte
// qui n'existe plus).
func verdict(session *Session, id, payload string) (string, string) {
	status, body, err := nakama.RPC(session, id, payload)
	switch {
	case err != nil:
		return "erreur", err.Error()
	case status == http.StatusUnauthorized:
		return "401", body
	case status == http.StatusInternalServerError:
		return "panne", body
	case status != http.StatusOK:
		return fmt.Sprintf("statut %d", status), body
	}
	var out map[string]any
	if json.Unmarshal([]byte(body), &out) == nil && errorCode(out) == "UNAUTHENTICATED" {
		return "UNAUTHENTICATED", body
	}
	return "accepté", body
}

// Diagnostic du défaut vu en CI. Nakama 3.42.0 note la révocation des sessions d'un compte
// supprimé à la seconde (SessionLogout → LocalSessionCache.RemoveAll) et ne refuse ensuite
// qu'un jeton émis STRICTEMENT avant cette seconde : un jeton émis dans la même seconde
// que la suppression reste valide jusqu'à son échéance. 200 comptes ont une rencontre en
// cours, sont supprimés, puis appellent tout de suite chaque RPC avec leur ancien jeton.
// Quoi que Nakama laisse passer, le module ne sert aucun compte supprimé : pas de réponse,
// pas de panne, et rien n'est recréé en base.
func TestDeletedAccountSessionRecreatesNothingEndToEnd(t *testing.T) {
	members := crowd(t, "jeton", 200)
	askAll(t, members, "")
	writes := watchWrites(t, members)
	var mu sync.Mutex
	counts := map[string]int{}
	accepted := [2]int{} // comptes dont le jeton passe encore l'authentification de Nakama
	samples := map[string]string{}
	each(members, 16, func(i int, m *member) {
		// Un compte sur deux rouvre sa session juste avant de se supprimer, comme un client
		// qui vient de démarrer : son jeton est émis dans la seconde de la suppression.
		fresh := i % 2
		if fresh == 1 {
			session, err := nakama.Authenticate(m.device)
			if err != nil || session.UserID != m.session.UserID {
				t.Errorf("compte n° %d, nouvelle session : %v", i, err)
				return
			}
			m.session = session
		}
		if err := nakama.DeleteAccount(m.session); err != nil {
			t.Errorf("compte n° %d : %v", i, err)
			return
		}
		passed := false
		for _, c := range afterDeletionCalls {
			payload := c.payload
			if c.id == "rpc_complete_encounter" {
				payload = m.payload
			}
			v, body := verdict(m.session, c.id, payload)
			passed = passed || v != "401"
			mu.Lock()
			counts[c.id+" "+v]++
			if v != "401" && v != "UNAUTHENTICATED" && samples[c.id+" "+v] == "" {
				samples[c.id+" "+v] = body
			}
			mu.Unlock()
		}
		if passed {
			mu.Lock()
			accepted[fresh]++
			mu.Unlock()
		}
	})
	keys := make([]string, 0, len(counts))
	for k := range counts {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	var report strings.Builder
	for _, k := range keys {
		fmt.Fprintf(&report, "\n  %s : %d", k, counts[k])
	}
	t.Logf("jetons encore acceptés par Nakama après la suppression du compte : %d sur %d émis à la création du compte, %d sur %d émis juste avant la suppression ; réponses :%s",
		accepted[0], len(members)/2, accepted[1], len(members)/2, report.String())
	// Sans jeton accepté, le module n'aurait rien eu à refuser : le test ne prouverait rien.
	if accepted[1] == 0 {
		t.Error("aucun jeton émis juste avant la suppression n'a passé l'authentification de Nakama : le module n'a pas été exercé")
	}
	for k, body := range samples {
		t.Errorf("%s avec la session d'un compte supprimé : %s", k, body)
	}
	if left := leftovers(t, users(members)); left != noLeftovers {
		t.Errorf("après les appels : %q (comptes, états, rencontres, signalements, projections, stockage, classements), attendu aucune ligne", left)
	}
	// Une projection lancée par un appel servi à tort s'écrirait juste après.
	time.Sleep(2 * time.Second)
	if left := leftovers(t, users(members)); left != noLeftovers {
		t.Errorf("deux secondes après les appels : %q", left)
	}
	// Une ligne recréée puis effacée aussitôt par le nettoyage ne laisse rien : le journal
	// des écritures, lui, la voit.
	if written := writes(); written != "" {
		t.Errorf("écritures pour des comptes supprimés, par table : %s", written)
	}
}

// watchWrites journalise, par des déclencheurs posés pour ce test, toute ligne insérée ou
// modifiée pour ces comptes dans les tables du jeu et dans celles de Nakama qui portent
// leurs données (stockage, classements). Elle voit une ligne recréée puis effacée aussitôt
// par le nettoyage. La fonction rendue donne le nombre d'écritures par table depuis son
// appel précédent (vide : aucune). Les déclencheurs sont retirés à la fin du test.
func watchWrites(t *testing.T, members []*member) func() string {
	t.Helper()
	tables := map[string]string{
		"player_state": "user_id", "encounters": "user_id", "plausibility_flags": "user_id", "derived_pending": "user_id",
		"storage": "user_id", "leaderboard_record": "owner_id",
	}
	script := `CREATE TABLE itest_watched (user_id uuid PRIMARY KEY);
		INSERT INTO itest_watched SELECT unnest(ARRAY[` + users(members) + `])::uuid;
		CREATE TABLE itest_writes (tbl text, user_id uuid);`
	drop := `DROP TABLE IF EXISTS itest_watched, itest_writes;`
	for table, column := range tables {
		script += `CREATE FUNCTION itest_note_` + table + `() RETURNS trigger LANGUAGE plpgsql AS $$
			BEGIN
				IF NEW.` + column + ` IN (SELECT user_id FROM itest_watched) THEN
					INSERT INTO itest_writes VALUES ('` + table + `', NEW.` + column + `);
				END IF;
				RETURN NEW;
			END $$;
			CREATE TRIGGER itest_note AFTER INSERT OR UPDATE ON ` + table + ` FOR EACH ROW EXECUTE FUNCTION itest_note_` + table + `();`
		drop = `DROP TRIGGER IF EXISTS itest_note ON ` + table + `; DROP FUNCTION IF EXISTS itest_note_` + table + `();` + drop
	}
	sqlExec(t, script)
	t.Cleanup(func() {
		if _, err := pg.SQL(drop); err != nil {
			t.Errorf("retrait des déclencheurs : %v", err)
		}
	})
	return func() string {
		out := sqlExec(t, `WITH taken AS (DELETE FROM itest_writes RETURNING tbl)
			SELECT string_agg(tbl || ' ' || n, ', ' ORDER BY tbl) FROM (SELECT tbl, count(*) AS n FROM taken GROUP BY tbl) AS c`)
		return strings.TrimSpace(out)
	}
}
