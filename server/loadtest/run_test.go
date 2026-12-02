package loadtest

import (
	"encoding/json"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestParseFlags(t *testing.T) {
	env := func(string) string { return "" }
	c, err := parseFlags([]string{"-players", "5", "-containers", "nakama=n1,postgres=p1"}, env)
	if err != nil || c.Players != 5 || c.Containers["postgres"] != "p1" || c.ServerKey != "dev-only-server-key" {
		t.Errorf("%+v, %v", c, err)
	}
	c, _ = parseFlags(nil, func(string) string { return "cle-de-staging" })
	if c.ServerKey != "cle-de-staging" {
		t.Errorf("clé %q", c.ServerKey)
	}
	for _, args := range [][]string{{"-players", "0"}, {"-containers", "nakama"}, {"-death-rate", "2"}, {"-inconnu"}} {
		if _, err := parseFlags(args, env); err == nil {
			t.Errorf("%v accepté", args)
		}
	}
}

func TestCells(t *testing.T) {
	zone, err := cells("891f1d48a37ffff", 2)
	if err != nil || len(zone) != 19 || zone[0] != "891f1d48a37ffff" {
		t.Errorf("%v, %v", zone, err)
	}
	if _, err := cells("pas-une-cellule", 1); err == nil {
		t.Error("cellule invalide acceptée")
	}
}

// Bout en bout contre le faux serveur : les joueurs arrivent, jouent jusqu'à
// l'échéance, et le rapport est écrit en Markdown et en JSON.
func TestRunWritesReports(t *testing.T) {
	fake := &fakeNakama{}
	server := httptest.NewServer(fake)
	defer server.Close()
	out := filepath.Join(t.TempDir(), "rapport")
	var stdout, stderr strings.Builder
	getenv := func(name string) string {
		if name == "NAKAMA_SERVER_KEY" {
			return "cle"
		}
		return ""
	}
	code := Main([]string{"-url", server.URL, "-balance", balanceDir, "-players", "4", "-ramp", "100ms",
		"-duration", "300ms", "-out", out}, getenv, &stdout, &stderr)
	if code != 0 {
		t.Fatalf("code %d, %s\n%s", code, stderr.String(), stdout.String())
	}
	data, err := os.ReadFile(out + ".json")
	if err != nil {
		t.Fatal(err)
	}
	var report Report
	if err := json.Unmarshal(data, &report); err != nil || report.PlayersOnline != 4 || report.Encounters.Issued != 4 || !report.Verdict.Held {
		t.Errorf("rapport %+v, %v", report, err)
	}
	if md, _ := os.ReadFile(out + ".md"); string(md) != stdout.String() || !strings.Contains(stdout.String(), "charge TENUE") {
		t.Errorf("rapport Markdown :\n%s", md)
	}
	// Serveur en panne : la charge n'est pas tenue (code 1) ; réglages illisibles : code 2.
	fake.replies = map[string]string{"rpc_get_profile": "500"}
	if code := Main([]string{"-url", server.URL, "-balance", balanceDir, "-players", "1", "-ramp", "0s", "-duration", "50ms"}, getenv, &stdout, &stderr); code != 1 {
		t.Errorf("panne : code %d", code)
	}
	for _, args := range [][]string{{"-balance", t.TempDir()}, {"-players", "x"}, {"-balance", balanceDir, "-cell", "x"}, {"-balance", balanceDir, "-out", "/dossier/absent/r", "-players", "1", "-ramp", "0s", "-duration", "10ms", "-url", server.URL}} {
		if code := Main(args, getenv, &stdout, &stderr); code != 2 {
			t.Errorf("%v : code %d", args, code)
		}
	}
}
