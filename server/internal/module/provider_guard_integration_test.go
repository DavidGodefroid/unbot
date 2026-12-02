//go:build integration

package module

import (
	"context"
	"database/sql"
	"testing"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"
	_ "github.com/jackc/pgx/v5/stdlib" // pilote « pgx » de database/sql

	"github.com/davidgodefroid/unbot/server/internal/itest"
)

// Issue #423 : les écritures des hooks Apple et Google contre la table users de Nakama
// 3.42.0 (schéma créé par « nakama migrate up »). Les jetons Apple et Google ne peuvent
// pas être obtenus en test : Nakama les vérifie auprès des fournisseurs. Les lignes
// posées ici sont donc celles que Nakama écrit (server/core_link.go, LinkGoogle ;
// server/core_authenticate.go, AuthenticateGoogle) : nom et photo Google recopiés.
func TestProviderGuardsOnNakamaSchema(t *testing.T) {
	if !itest.Enabled() {
		t.Skip("UNBOT_INTEGRATION=1 pour lancer ce test contre PostgreSQL")
	}
	pg, err := itest.StartPostgres("module")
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
	reg := &fakeRegistrar{}
	if err := registerProviderGuards(reg, db); err != nil {
		t.Fatal(err)
	}
	// Comptes : créé par Google (nom et photo Google), lié à Google avec un pseudonyme
	// choisi (photo recopiée), créé par appareil (sans pseudonyme), sans pseudonyme avant
	// une liaison Google.
	const (
		googleCreated = "00000000-0000-4000-8000-000000000101"
		linked        = "00000000-0000-4000-8000-000000000102"
		device        = "00000000-0000-4000-8000-000000000103"
		beforeLink    = "00000000-0000-4000-8000-000000000104"
	)
	if _, err := pg.SQL(`INSERT INTO users (id, username, display_name, avatar_url) VALUES
		('` + googleCreated + `', 'genere1', 'Jean Dupont', 'https://lh3.googleusercontent.com/a/photo'),
		('` + linked + `', 'genere2', 'Zoé', 'https://lh3.googleusercontent.com/a/photo'),
		('` + device + `', 'genere3', NULL, NULL),
		('` + beforeLink + `', 'genere4', '', NULL)`); err != nil {
		t.Fatal(err)
	}
	ctxOf := func(user string) context.Context {
		return context.WithValue(context.Background(), runtime.RUNTIME_CTX_USER_ID, user) //nolint:revive,staticcheck // clé imposée par Nakama
	}
	logger := &fakeLogger{}
	if err := reg.hooks["RegisterAfterAuthenticateGoogle"].(afterGoogleAuth)(ctxOf(googleCreated), logger, nil, nil, &api.Session{Created: true}, &api.AuthenticateGoogleRequest{}); err != nil {
		t.Fatal(err)
	}
	if err := reg.hooks["RegisterAfterLinkGoogle"].(afterGoogleLink)(ctxOf(linked), logger, nil, nil, &api.LinkGoogleRequest{}); err != nil {
		t.Fatal(err)
	}
	if err := reg.hooks["RegisterAfterAuthenticateDevice"].(afterDeviceAuth)(ctxOf(device), logger, nil, nil, &api.Session{Created: true}, &api.AuthenticateDeviceRequest{}); err != nil {
		t.Fatal(err)
	}
	if _, err := reg.hooks["RegisterBeforeLinkGoogle"].(linkGoogleHook)(ctxOf(beforeLink), logger, nil, nil, &api.LinkGoogleRequest{}); err != nil {
		t.Fatal(err)
	}
	// Une connexion Google à un compte existant garde le pseudonyme choisi.
	if err := reg.hooks["RegisterAfterAuthenticateGoogle"].(afterGoogleAuth)(ctxOf(linked), logger, nil, nil, &api.Session{Created: false}, &api.AuthenticateGoogleRequest{}); err != nil {
		t.Fatal(err)
	}
	rows, err := pg.SQL(`SELECT username || '|' || COALESCE(display_name, '∅') || '|' || COALESCE(avatar_url, '∅') FROM users
		WHERE id::text LIKE '00000000-0000-4000-8000-0000000001%' ORDER BY id`)
	const want = "genere1|genere1|∅\ngenere2|Zoé|∅\ngenere3|genere3|∅\ngenere4|genere4|∅"
	if err != nil || rows != want {
		t.Errorf("comptes après les hooks :\n%s\n%v ; attendu :\n%s", rows, err, want)
	}
}
