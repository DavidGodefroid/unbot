//go:build integration

package module

import (
	"context"
	"database/sql"
	"testing"

	_ "github.com/jackc/pgx/v5/stdlib" // pilote « pgx » de database/sql

	"github.com/davidgodefroid/unbot/server/internal/itest"
)

// ADR 0013, point 6 : la passe sur les comptes existants, contre la table users de
// Nakama 3.42.0. L'adresse et la photo sont effacées, un pseudonyme vide (ou NULL) prend
// le nom d'utilisateur ; un pseudonyme choisi et l'utilisateur système ne sont pas touchés.
// La passe est idempotente : la seconde ne change rien.
func TestScrubAccountsOnNakamaSchema(t *testing.T) {
	if !itest.Enabled() {
		t.Skip("UNBOT_INTEGRATION=1 pour lancer ce test contre PostgreSQL")
	}
	pg, err := itest.StartPostgres("scrub")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(pg.Stop)
	if err := itest.MigrateNakama(pg); err != nil {
		t.Fatal(err)
	}
	db, err := sql.Open("pgx", pg.HostDSN)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = db.Close() })
	if _, err := pg.SQL(`INSERT INTO users (id, username, display_name, avatar_url, email) VALUES
		('00000000-0000-4000-8000-000000000201', 'genere1', 'Jean Dupont', 'https://exemple.fr/photo', 'jean@exemple.fr'),
		('00000000-0000-4000-8000-000000000202', 'genere2', '', NULL, NULL),
		('00000000-0000-4000-8000-000000000203', 'genere3', NULL, '', NULL),
		('00000000-0000-4000-8000-000000000204', 'genere4', 'Zoé', NULL, NULL)`); err != nil {
		t.Fatal(err)
	}
	system := func() string {
		row, err := pg.SQL(`SELECT concat_ws('|', username, display_name, avatar_url, email) FROM users WHERE id = '00000000-0000-0000-0000-000000000000'`)
		if err != nil {
			t.Fatal(err)
		}
		return row
	}
	before := system()
	scrubbed, err := scrubAccounts(context.Background(), db)
	if err != nil || scrubbed != 3 {
		t.Errorf("première passe : %d compte(s), %v ; attendu 3", scrubbed, err)
	}
	if again, err := scrubAccounts(context.Background(), db); err != nil || again != 0 {
		t.Errorf("seconde passe : %d compte(s), %v ; attendu 0 (idempotente)", again, err)
	}
	rows, err := pg.SQL(`SELECT concat_ws('|', username, COALESCE(display_name, '∅'), COALESCE(avatar_url, '∅'), COALESCE(email, '∅')) FROM users
		WHERE id::text LIKE '00000000-0000-4000-8000-0000000002%' ORDER BY id`)
	const want = "genere1|Jean Dupont|∅|∅\ngenere2|genere2|∅|∅\ngenere3|genere3|∅|∅\ngenere4|Zoé|∅|∅"
	if err != nil || rows != want {
		t.Errorf("comptes après la passe :\n%s\n%v ; attendu :\n%s", rows, err, want)
	}
	if after := system(); after != before {
		t.Errorf("utilisateur système modifié : %q, avant %q", after, before)
	}
}
