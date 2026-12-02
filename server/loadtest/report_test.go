package main

import (
	"context"
	"encoding/json"
	"errors"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestPercentilesUseNearestRank(t *testing.T) {
	r := NewRecorder()
	for i := 1; i <= 100; i++ {
		r.Record("op", codeOK, time.Duration(i)*time.Millisecond)
	}
	r.Record("op", codeTransport, time.Hour) // sans réponse : pas de latence
	r.Record("autre", "RATE_LIMITED", 0)
	r.Record("autre", "NOT_FOUND", 0)
	stats := r.Snapshot(10 * time.Second)
	if other := stats[0]; other.Op != "autre" || other.Calls != 2 || other.Failures != 1 {
		t.Errorf("erreurs du contrat : %+v", other)
	}
	s := stats[1]
	if s.P50Ms != 50 || s.P95Ms != 95 || s.P99Ms != 99 || s.MaxMs != 100 {
		t.Errorf("centiles %+v", s)
	}
	if s.Calls != 101 || s.Failures != 1 || s.PerSec != 10.1 {
		t.Errorf("appels %d, échecs %d, %v par seconde", s.Calls, s.Failures, s.PerSec)
	}
	if percentileMs(nil, 50) != 0 {
		t.Error("centile d'une liste vide")
	}
}

func TestVerdictNamesEachReason(t *testing.T) {
	c := Config{MaxFailRate: 0.01, MaxP95: 200 * time.Millisecond, MaxP99: time.Second}
	held := &Report{Players: 2, PlayersOnline: 2, ElapsedS: 10, Ops: []OpStats{{Op: "a", Calls: 200, Failures: 1, P95Ms: 200, P99Ms: 1000}}}
	held.judge(c)
	if !held.Verdict.Held || held.CallsPerSec != 20 {
		t.Errorf("charge tenue jugée %+v", held)
	}
	failed := &Report{Players: 3, PlayersOnline: 2, Encounters: Encounters{Implausible: 1},
		Ops: []OpStats{{Op: "a", Calls: 100, Failures: 2, P95Ms: 201, P99Ms: 1001}}}
	failed.judge(c)
	text := strings.Join(failed.Verdict.Reasons, "\n")
	for _, want := range []string{"a : p95", "a : p99", "2 joueurs connectés sur 3", "1 résumés honnêtes rejetés", "2.000 % d'appels en échec"} {
		if !strings.Contains(text, want) {
			t.Errorf("raison absente : %q dans\n%s", want, text)
		}
	}
	empty := &Report{}
	empty.judge(c)
	if empty.Verdict.Held {
		t.Error("un test sans appel est jugé tenu")
	}
}

func TestMarkdownReport(t *testing.T) {
	r := &Report{Players: 1, PlayersOnline: 1, ElapsedS: 61,
		Ops:       []OpStats{{Op: "rpc_get_profile", Calls: 3, Codes: map[string]int{"OK": 2, "HTTP_500": 1}}},
		Resources: []Usage{{Name: "nakama", Samples: 2, CPUMean: 12.5, CPUMax: 20, MemMaxMiB: 80}}, ResourceErrors: 1,
		Verdict: Verdict{Reasons: []string{"trop lent"}}}
	text := r.Markdown()
	for _, want := range []string{"charge NON TENUE", "**Non tenu** : trop lent", "| `rpc_get_profile` | 3 |", "OK 2, HTTP_500 1", "| nakama | 2 | 12.5 | 20.0 | 80 |", "1 relevé(s)", "durée réelle 1m1s"} {
		if !strings.Contains(text, want) {
			t.Errorf("%q absent de :\n%s", want, text)
		}
	}
}

func TestSamplerReadsDockerStats(t *testing.T) {
	original, calls := DockerStats, 0
	DockerStats = func(_ context.Context, names []string) ([]byte, error) {
		calls++
		if strings.Join(names, ",") != "unbot-nakama-1,unbot-postgres-1" {
			t.Errorf("conteneurs %v", names)
		}
		switch calls {
		case 1:
			return []byte(`{"Name":"unbot-nakama-1","CPUPerc":"10.00%","MemUsage":"100MiB / 15.6GiB"}
{"Name":"unbot-postgres-1","CPUPerc":"bad","MemUsage":"1GiB / 15.6GiB"}
pas du json
{"Name":"inconnu","CPUPerc":"1%","MemUsage":"1MiB / 1GiB"}
`), nil
		case 2:
			return nil, errors.New("docker absent")
		default:
			return []byte(`{"Name":"unbot-nakama-1","CPUPerc":"30.00%","MemUsage":"200MiB / 15.6GiB"}
{"Name":"unbot-postgres-1","CPUPerc":"5%","MemUsage":"1GiB / 15.6GiB"}
`), nil
		}
	}
	defer func() { DockerStats = original }()
	ctx, cancel := context.WithTimeout(context.Background(), 200*time.Millisecond)
	defer cancel()
	s := &Sampler{Containers: map[string]string{"nakama": "unbot-nakama-1", "postgres": "unbot-postgres-1"}, Every: 50 * time.Millisecond}
	s.Run(ctx)
	usage, errs := s.Result()
	if calls < 3 || len(usage) != 2 || errs != 4 {
		t.Fatalf("%d relevés, %+v, %d erreurs", calls, usage, errs)
	}
	nakama := usage[0]
	if nakama.Name != "nakama" || nakama.CPUMax != 30 || nakama.MemMaxMiB != 200 || nakama.CPUMean <= 10 || nakama.CPUMean >= 30 {
		t.Errorf("nakama : %+v", nakama)
	}
	if usage[1].MemMaxMiB != 1024 {
		t.Errorf("postgres : %+v", usage[1])
	}
	(&Sampler{}).Run(ctx) // sans conteneur : rien à relever
}

func TestParseMiB(t *testing.T) {
	for text, want := range map[string]float64{"512KiB": 0.5, "1.5GiB": 1536, "3MiB": 3, "1048576B": 1, "1MB": 1e6 / (1 << 20)} {
		if got, err := parseMiB(text); err != nil || got != want {
			t.Errorf("%s : %v, %v", text, got, err)
		}
	}
	for _, text := range []string{"12", "xMiB"} {
		if _, err := parseMiB(text); err == nil {
			t.Errorf("%s accepté", text)
		}
	}
}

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
	code := run([]string{"-url", server.URL, "-balance", balanceDir, "-players", "4", "-ramp", "100ms",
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
	if code := run([]string{"-url", server.URL, "-balance", balanceDir, "-players", "1", "-ramp", "0s", "-duration", "50ms"}, getenv, &stdout, &stderr); code != 1 {
		t.Errorf("panne : code %d", code)
	}
	for _, args := range [][]string{{"-balance", t.TempDir()}, {"-players", "x"}, {"-balance", balanceDir, "-cell", "x"}, {"-balance", balanceDir, "-out", "/dossier/absent/r", "-players", "1", "-ramp", "0s", "-duration", "10ms", "-url", server.URL}} {
		if code := run(args, getenv, &stdout, &stderr); code != 2 {
			t.Errorf("%v : code %d", args, code)
		}
	}
}
