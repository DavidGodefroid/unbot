package loadtest

import (
	"fmt"
	"slices"
	"sort"
	"strings"
	"time"
)

// Report est le rapport d'un test de charge.
type Report struct {
	StartedAt      string     `json:"started_at"`
	URL            string     `json:"url"`
	Players        int        `json:"players"`
	PlayersOnline  int        `json:"players_online"`
	RampS          float64    `json:"ramp_s"`
	DurationS      float64    `json:"duration_s"`
	ElapsedS       float64    `json:"elapsed_s"`
	Encounters     Encounters `json:"encounters"`
	Ops            []OpStats  `json:"ops"`
	Calls          int        `json:"calls"`
	CallsPerSec    float64    `json:"calls_per_sec"`
	Failures       int        `json:"failures"`
	Resources      []Usage    `json:"resources"`
	ResourceErrors int        `json:"resource_errors"`
	Generator      Generator  `json:"generator"`
	Verdict        Verdict    `json:"verdict"`
}

// Generator dit ce que le générateur a consommé : s'il approche du nombre de cœurs de
// la machine, c'est elle qui limite la mesure, pas le serveur.
type Generator struct {
	HostCPUs     int     `json:"host_cpus"`
	CPUCores     float64 `json:"cpu_cores_used"`
	HostLoad1Max float64 `json:"host_load1_max"` // charge moyenne sur 1 min la plus haute
}

// Verdict dit si la charge est tenue, et sinon pourquoi.
type Verdict struct {
	Held    bool     `json:"held"`
	Reasons []string `json:"reasons"`
}

// Thresholds sont les seuils au-delà desquels la charge n'est pas tenue.
type Thresholds struct {
	MaxFailRate    float64       // part des appels en échec
	MaxP95, MaxP99 time.Duration // centiles de latence de chaque opération
}

// judge totalise les appels et rend le verdict : tous les joueurs connectés, aucune
// rencontre rejetée, une part d'échecs sous le seuil, et des latences sous les seuils
// pour chaque opération.
func (r *Report) judge(c Thresholds) {
	var reasons []string
	for _, op := range r.Ops {
		r.Calls += op.Calls
		r.Failures += op.Failures
		if op.P95Ms > ms(c.MaxP95) {
			reasons = append(reasons, fmt.Sprintf("%s : p95 de %.1f ms, au-dessus de %v", op.Op, op.P95Ms, c.MaxP95))
		}
		if op.P99Ms > ms(c.MaxP99) {
			reasons = append(reasons, fmt.Sprintf("%s : p99 de %.1f ms, au-dessus de %v", op.Op, op.P99Ms, c.MaxP99))
		}
	}
	if r.ElapsedS > 0 {
		r.CallsPerSec = float64(r.Calls) / r.ElapsedS
	}
	if r.PlayersOnline < r.Players {
		reasons = append(reasons, fmt.Sprintf("%d joueurs connectés sur %d", r.PlayersOnline, r.Players))
	}
	if r.Encounters.Implausible > 0 {
		reasons = append(reasons, fmt.Sprintf("%d résumés honnêtes rejetés IMPLAUSIBLE", r.Encounters.Implausible))
	}
	if r.Calls == 0 {
		reasons = append(reasons, "aucun appel mesuré")
	} else if rate := float64(r.Failures) / float64(r.Calls); rate > c.MaxFailRate {
		reasons = append(reasons, fmt.Sprintf("%.3f %% d'appels en échec, au-dessus de %.3f %%", 100*rate, 100*c.MaxFailRate))
	}
	r.Verdict = Verdict{Held: len(reasons) == 0, Reasons: reasons}
}

// Markdown rend le rapport lisible, à coller dans une PR ou un compte rendu.
func (r *Report) Markdown() string {
	var b strings.Builder
	verdict := "TENUE"
	if !r.Verdict.Held {
		verdict = "NON TENUE"
	}
	fmt.Fprintf(&b, "## Test de charge : %d joueurs, charge %s\n\n", r.Players, verdict)
	fmt.Fprintf(&b, "- Début : %s, cible %s\n", r.StartedAt, r.URL)
	fmt.Fprintf(&b, "- Montée %v, mesure %v, durée réelle %v\n", sec(r.RampS), sec(r.DurationS), sec(r.ElapsedS).Round(time.Second))
	fmt.Fprintf(&b, "- Joueurs connectés : %d sur %d\n", r.PlayersOnline, r.Players)
	e := r.Encounters
	fmt.Fprintf(&b, "- Rencontres : %d délivrées (nouvelles), %d redélivrées, %d créditées (dont %d morts), %d rejetées IMPLAUSIBLE ; %d groupes joués en local faute de rencontre\n",
		e.Issued, e.Redelivered, e.Completed, e.Died, e.Implausible, e.Local)
	fmt.Fprintf(&b, "- Appels : %d, soit %.1f par seconde en moyenne ; %d en échec\n", r.Calls, r.CallsPerSec, r.Failures)
	g := r.Generator
	fmt.Fprintf(&b, "- Machine de test : %d cœurs, charge sur 1 min jusqu'à %.2f ; générateur : %.3f cœur\n", g.HostCPUs, g.HostLoad1Max, g.CPUCores)
	if g.HostCPUs > 0 && g.HostLoad1Max > float64(g.HostCPUs) {
		b.WriteString("- **Machine de test saturée** : les latences mesurent aussi la machine, pas seulement le serveur\n")
	}
	for _, reason := range r.Verdict.Reasons {
		fmt.Fprintf(&b, "- **Non tenu** : %s\n", reason)
	}
	b.WriteString("\n| Opération | Appels | Par s | p50 ms | p95 ms | p99 ms | max ms | Codes |\n|---|---:|---:|---:|---:|---:|---:|---|\n")
	for _, op := range r.Ops {
		fmt.Fprintf(&b, "| `%s` | %d | %.2f | %.1f | %.1f | %.1f | %.1f | %s |\n",
			op.Op, op.Calls, op.PerSec, op.P50Ms, op.P95Ms, op.P99Ms, op.MaxMs, codes(op.Codes))
	}
	if len(r.Resources) > 0 || r.ResourceErrors > 0 {
		b.WriteString("\n| Conteneur | Relevés | CPU moyen % | CPU max % | Mémoire max Mio |\n|---|---:|---:|---:|---:|\n")
		for _, u := range r.Resources {
			fmt.Fprintf(&b, "| %s | %d | %.1f | %.1f | %.0f |\n", u.Name, u.Samples, u.CPUMean, u.CPUMax, u.MemMaxMiB)
		}
		if r.ResourceErrors > 0 {
			fmt.Fprintf(&b, "\n%d relevé(s) de docker stats illisible(s).\n", r.ResourceErrors)
		}
		b.WriteString("\nCPU : 100 % = un cœur entier (docker stats).\n")
	}
	return b.String()
}

func sec(s float64) time.Duration { return time.Duration(s * float64(time.Second)) }

// codes rend « OK 120, RATE_LIMITED 3 », OK d'abord puis par ordre alphabétique.
func codes(counts map[string]int) string {
	names := make([]string, 0, len(counts))
	for name := range counts {
		names = append(names, name)
	}
	sort.Strings(names)
	if i := slices.Index(names, codeOK); i > 0 {
		names = append([]string{codeOK}, slices.Delete(names, i, i+1)...)
	}
	parts := make([]string, len(names))
	for i, name := range names {
		parts[i] = fmt.Sprintf("%s %d", name, counts[name])
	}
	return strings.Join(parts, ", ")
}
