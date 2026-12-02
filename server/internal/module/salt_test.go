package module

import (
	"context"
	"database/sql"
	"strings"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/balance"
)

// ADR 0013 : le sel de la menace est obligatoire hors développement, et la valeur de
// développement de server/.env.example y est refusée.
func TestThreatSalt(t *testing.T) {
	// Valeur factice construite à l'exécution : 36 octets, rien d'un vrai sel.
	secret := strings.Repeat("sel-factice-", 3)
	cases := []struct {
		mode, salt, want, err string
	}{
		{"development", "", DevThreatSalt, ""},
		{"development", "sel-local", "sel-local", ""},
		{"development", DevThreatSalt, DevThreatSalt, ""},
		{"production", secret, secret, ""},
		{"staging", secret, secret, ""},
		{"", secret, secret, ""},
		{"production", "", "", "absent"},
		{"", "", "", "absent"},
		{"Development", "", "", "absent"}, // seule la valeur exacte vaut développement
		{"production", DevThreatSalt, "", "valeur de développement"},
		{"", DevThreatSalt, "", "valeur de développement"},
		{"production", "dev-only-" + secret, "", "valeur de développement"},
		{"production", secret[:minSaltLength-1], "", "trop court"},
	}
	for _, tc := range cases {
		env := map[string]string{EnvMode: tc.mode, EnvThreatSalt: tc.salt}
		got, err := threatSalt(func(key string) string { return env[key] })
		if got != tc.want || (err == nil) != (tc.err == "") || (err != nil && !strings.Contains(err.Error(), tc.err)) {
			t.Errorf("mode %q, sel %q : %q, %v ; attendu %q, %q", tc.mode, tc.salt, got, err, tc.want, tc.err)
		}
		if err != nil && strings.Contains(err.Error(), tc.salt) && tc.salt != "" {
			t.Errorf("l'erreur cite le sel : %v", err)
		}
	}
}

// Hors développement, sans sel ou avec la valeur de développement, le module ne se charge
// pas : aucun RPC n'est enregistré.
func TestInitRefusesWithoutSalt(t *testing.T) {
	for _, salt := range []string{"", DevThreatSalt} {
		reg := &fakeRegistrar{rpcs: map[string]RPCFunc{}}
		env := map[string]string{balance.DirEnv: "../../../balance", EnvMode: "production", EnvThreatSalt: salt}
		err := Init(context.Background(), &fakeLogger{}, sql.OpenDB(brokenDB{}), &fakeNakama{}, reg, func(key string) string { return env[key] })
		if err == nil || !strings.Contains(err.Error(), EnvThreatSalt) || len(reg.rpcs) != 0 {
			t.Errorf("sel %q hors développement : %v, %d RPC enregistrés", salt, err, len(reg.rpcs))
		}
	}
}
