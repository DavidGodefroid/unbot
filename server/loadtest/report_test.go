package loadtest

import (
	"strings"
	"testing"
	"time"
)

func TestVerdictNamesEachReason(t *testing.T) {
	c := Thresholds{MaxFailRate: 0.01, MaxP95: 200 * time.Millisecond, MaxP99: time.Second}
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
