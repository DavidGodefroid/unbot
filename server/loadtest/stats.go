package loadtest

import (
	"math"
	"slices"
	"sort"
	"sync"
	"time"
)

// Codes d'issue d'un appel, en plus des codes d'erreur du contrat (docs/rpc.md).
const (
	codeOK = "OK"
	// codeTransport : pas de réponse exploitable (connexion refusée, délai dépassé, corps
	// illisible). Toujours un échec du serveur ou de la machine de test.
	codeTransport = "TRANSPORT"
)

// expectedCodes sont les issues qu'un joueur honnête rencontre normalement : elles ne
// comptent pas comme des échecs du serveur. Une clé est un code, ou « opération code » :
// le refus d'un jeton de rafraîchissement échu, après quoi le joueur se réauthentifie.
var expectedCodes = map[string]bool{"RATE_LIMITED": true, "session_refresh HTTP_401": true}

// Recorder accumule les mesures de tous les joueurs simulés. Sûr en concurrence.
type Recorder struct {
	mu        sync.Mutex
	latencies map[string][]time.Duration // par opération, appels réussis ou en erreur du contrat
	codes     map[string]map[string]int  // par opération puis par code
	players   int                        // joueurs connectés
	encounter Encounters
}

// Encounters compte les rencontres par issue.
type Encounters struct {
	Issued      int `json:"issued"`      // nouvelles rencontres, chacune comptée une fois
	Redelivered int `json:"redelivered"` // déjà jouées, redélivrées faute de résumé reçu
	Completed   int `json:"completed"`   // créditées, morts comprises
	Died        int `json:"died"`
	Implausible int `json:"implausible"` // rejetées : le générateur ou le serveur se trompe
	Local       int `json:"local"`       // groupes joués sans rencontre du serveur (panne)
}

// NewRecorder rend un enregistreur vide.
func NewRecorder() *Recorder {
	return &Recorder{latencies: map[string][]time.Duration{}, codes: map[string]map[string]int{}}
}

// Record note un appel de l'opération op : sa durée et son code (codeOK, code du contrat,
// ou codeTransport, dont la durée n'est pas comptée dans les latences).
func (r *Recorder) Record(op, code string, elapsed time.Duration) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if code != codeTransport {
		r.latencies[op] = append(r.latencies[op], elapsed)
	}
	if r.codes[op] == nil {
		r.codes[op] = map[string]int{}
	}
	r.codes[op][code]++
}

// PlayerOnline compte un joueur authentifié.
func (r *Recorder) PlayerOnline() {
	r.mu.Lock()
	r.players++
	r.mu.Unlock()
}

// Encounter compte une rencontre selon son issue : "issued", "redelivered",
// "completed", "died", "implausible", "local".
func (r *Recorder) Encounter(outcome string) {
	r.mu.Lock()
	defer r.mu.Unlock()
	switch outcome {
	case "issued":
		r.encounter.Issued++
	case "redelivered":
		r.encounter.Redelivered++
	case "local":
		r.encounter.Local++
	case "completed":
		r.encounter.Completed++
	case "died":
		r.encounter.Died++
	case "implausible":
		r.encounter.Implausible++
	}
}

// OpStats résume une opération.
type OpStats struct {
	Op     string         `json:"op"`
	Calls  int            `json:"calls"`
	PerSec float64        `json:"per_sec"`
	P50Ms  float64        `json:"p50_ms"`
	P95Ms  float64        `json:"p95_ms"`
	P99Ms  float64        `json:"p99_ms"`
	MaxMs  float64        `json:"max_ms"`
	Codes  map[string]int `json:"codes"`
	// Failures compte les appels en échec : transport, et erreurs du contrat hors
	// expectedCodes.
	Failures int `json:"failures"`
}

// Snapshot rend le résumé de chaque opération, triées par nom, pour une durée de mesure.
func (r *Recorder) Snapshot(window time.Duration) []OpStats {
	r.mu.Lock()
	defer r.mu.Unlock()
	ops := make([]string, 0, len(r.codes))
	for op := range r.codes {
		ops = append(ops, op)
	}
	sort.Strings(ops)
	out := make([]OpStats, 0, len(ops))
	for _, op := range ops {
		s := OpStats{Op: op, Codes: map[string]int{}}
		for code, n := range r.codes[op] {
			s.Codes[code] = n
			s.Calls += n
			if code != codeOK && !expectedCodes[code] && !expectedCodes[op+" "+code] {
				s.Failures += n
			}
		}
		if window > 0 {
			s.PerSec = float64(s.Calls) / window.Seconds()
		}
		sorted := slices.Clone(r.latencies[op])
		slices.Sort(sorted)
		s.P50Ms, s.P95Ms, s.P99Ms = percentileMs(sorted, 50), percentileMs(sorted, 95), percentileMs(sorted, 99)
		if len(sorted) > 0 {
			s.MaxMs = ms(sorted[len(sorted)-1])
		}
		out = append(out, s)
	}
	return out
}

// percentileMs rend le centile p (méthode du rang le plus proche) d'une liste triée, en
// millisecondes ; 0 pour une liste vide.
func percentileMs(sorted []time.Duration, p float64) float64 {
	if len(sorted) == 0 {
		return 0
	}
	rank := int(math.Ceil(p / 100 * float64(len(sorted))))
	return ms(sorted[min(max(rank, 1), len(sorted))-1])
}

func ms(d time.Duration) float64 { return math.Round(float64(d.Microseconds())/10) / 100 }
