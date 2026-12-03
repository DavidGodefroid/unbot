//go:build integration

package itest

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// Non-régression de la migration 0003 sur une base déjà peuplée par 0001 et 0002, où rien
// n'interdisait encore deux rencontres « issued » au même joueur. Elle ferme les plus
// anciennes (« expired ») avant de créer l'index unique, et réussit ; sans cela, la
// création de l'index échouait et la base restait à l'ancien schéma.
func TestMigration0003ClosesOlderOpenEncountersOnAPopulatedDatabase(t *testing.T) {
	database, err := StartPostgres("migration")
	if err != nil {
		t.Fatal(err)
	}
	defer database.Stop()
	// Les deux premières migrations seules, comme une base d'avant la troisième.
	early := t.TempDir()
	if err := os.Chmod(early, 0o755); err != nil { //nolint:gosec // dossier monté en lecture seule dans le conteneur
		t.Fatal(err)
	}
	for _, name := range []string{"0001_init.sql", "0002_retention_indexes.sql"} {
		data, err := os.ReadFile(filepath.Join(ServerDir(), "migrations", name))
		if err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(filepath.Join(early, name), data, 0o644); err != nil { //nolint:gosec // fichier public du dépôt
			t.Fatal(err)
		}
	}
	if out, err := database.ApplyMigrationsFrom(early); err != nil || !strings.Contains(out, "2 appliquée(s), 0 déjà en place") {
		t.Fatalf("migrations 0001 et 0002 : %q, %v", out, err)
	}
	run := func(script string) string {
		t.Helper()
		out, err := database.SQL(script)
		if err != nil {
			t.Fatalf("%s : %v", script, err)
		}
		return out
	}
	const double, single, mixed = "00000000-0000-4000-8000-00000000000a", "00000000-0000-4000-8000-00000000000b", "00000000-0000-4000-8000-00000000000c"
	// id 1 à 3 : trois « issued » du même joueur, la plus récente au milieu des identifiants ;
	// 4 : seule « issued » d'un joueur ; 5 et 6 : une terminée et une « issued » d'un autre ;
	// 7 et 8 : deux rencontres d'escouade « issued », sans joueur ; 9 et 10 : deux
	// « issued » du même instant, départagées par l'identifiant.
	run(`INSERT INTO encounters (id, user_id, match_id, seed, wave, composition, issued_at, expires_at, status)
		SELECT ('00000000-0000-4000-8000-0000000000' || lpad(n::text, 2, '0'))::uuid, u::uuid, m, 1, 1, '{"robots":[],"threat_level":4}', now() - age, now() - age + interval '1 hour', s
		FROM (VALUES
			(1, '` + double + `', NULL, interval '50 minutes', 'issued'), (2, '` + double + `', NULL, interval '5 minutes', 'issued'),
			(3, '` + double + `', NULL, interval '20 minutes', 'issued'), (4, '` + single + `', NULL, interval '10 minutes', 'issued'),
			(5, '` + mixed + `', NULL, interval '40 minutes', 'completed'), (6, '` + mixed + `', NULL, interval '30 minutes', 'issued'),
			(7, NULL, 'match-a', interval '15 minutes', 'issued'), (8, NULL, 'match-a', interval '14 minutes', 'issued'),
			(9, '00000000-0000-4000-8000-00000000000d', NULL, interval '0', 'issued'), (10, '00000000-0000-4000-8000-00000000000d', NULL, interval '0', 'issued')
		) AS v(n, u, m, age, s)`)
	out, err := database.ApplyMigrations()
	if err != nil || !strings.Contains(out, "3 appliquée(s), 2 déjà en place") {
		t.Fatalf("migrations 0003 à 0005 sur la base peuplée : %q, %v", out, err)
	}
	got := run(`SELECT string_agg(right(id::text, 2) || ' ' || status, ', ' ORDER BY id) FROM encounters`)
	want := "01 expired, 02 issued, 03 expired, 04 issued, 05 completed, 06 issued, 07 issued, 08 issued, 09 expired, 10 issued"
	if got != want {
		t.Errorf("rencontres après la migration :\n%s\nattendu :\n%s", got, want)
	}
	// L'index est en place et tient : une seconde « issued » du même joueur est refusée,
	// une rencontre d'escouade de plus ne l'est pas.
	if index := run(`SELECT count(*) FROM pg_indexes WHERE indexname = 'encounters_one_issued_per_user'`); index != "1" {
		t.Fatalf("index unique absent après la migration")
	}
	if _, err := database.SQL(`INSERT INTO encounters (id, user_id, seed, wave, composition, expires_at) VALUES (gen_random_uuid(), '` + single + `', 1, 1, '{}', now())`); err == nil ||
		!strings.Contains(err.Error(), "encounters_one_issued_per_user") {
		t.Errorf("seconde rencontre « issued » du même joueur : %v", err)
	}
	run(`INSERT INTO encounters (id, match_id, seed, wave, composition, expires_at) VALUES (gen_random_uuid(), 'match-a', 1, 1, '{}', now())`)
	// Le reste de la migration a passé aussi : colonnes ajoutées, menace retirée des compositions.
	if left := run(`SELECT count(*) FROM encounters WHERE composition ? 'threat_level'`); left != "0" {
		t.Errorf("%s composition(s) portent encore le niveau de menace", left)
	}
	run(`SELECT completed_at, cell_kills_applied FROM encounters LIMIT 1; SELECT attempts, next_attempt_at FROM derived_pending LIMIT 1; SELECT xp FROM player_state LIMIT 1`)
	// 0005 (ADR 0016) : les rencontres existantes ont un niveau d'appareil nul ; seul A à D
	// est admis ensuite.
	if tiers := run(`SELECT count(*) FILTER (WHERE device_tier IS NULL) || '/' || count(*) FROM encounters`); tiers != "11/11" {
		t.Errorf("niveaux nuls après 0005 : %s", tiers)
	}
	if _, err := database.SQL(`UPDATE encounters SET device_tier = 'E' WHERE id = '00000000-0000-4000-8000-000000000001'`); err == nil {
		t.Errorf("niveau E admis par la contrainte de 0005")
	}
	run(`UPDATE encounters SET device_tier = 'D' WHERE id = '00000000-0000-4000-8000-000000000001'`)
	// Rejouées, les cinq migrations ne refont rien.
	if out, err := database.ApplyMigrations(); err != nil || !strings.Contains(out, "0 appliquée(s), 5 déjà en place") {
		t.Errorf("migrations rejouées : %q, %v", out, err)
	}
}
