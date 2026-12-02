// Commande loadtest : joueurs simulés contre un serveur Nakama qui porte le module
// d'Unbot (docs/spec.md, section 6, « Exploitation » ; procédure dans README.md).
//
//	go run ./loadtest -players 1000 -ramp 2m -duration 10m \
//	  -containers nakama=unbot-nakama-1,postgres=unbot-postgres-1 -out rapport
package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"math/rand/v2"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"syscall"
	"time"

	"github.com/uber/h3-go/v4"

	"github.com/davidgodefroid/unbot/server/internal/balance"
)

// Config règle un test de charge.
type Config struct {
	URL         string
	ServerKey   string
	BalanceDir  string
	Players     int
	Ramp        time.Duration
	Duration    time.Duration
	Seed        uint64
	CenterCell  string
	CellRadius  int
	DeathRate   float64
	Containers  map[string]string
	SampleEvery time.Duration
	Out         string // préfixe des fichiers de rapport (.md et .json), vide : aucun
	MaxFailRate float64
	MaxP95      time.Duration
	MaxP99      time.Duration
}

func parseFlags(args []string, getenv func(string) string) (Config, error) {
	c := Config{Containers: map[string]string{}}
	fs := flag.NewFlagSet("loadtest", flag.ContinueOnError)
	fs.StringVar(&c.URL, "url", "http://127.0.0.1:7350", "adresse HTTP de Nakama")
	// La clé serveur n'est pas un secret dans un client (elle est embarquée dans l'appli),
	// mais elle change par environnement : variable NAKAMA_SERVER_KEY.
	c.ServerKey = getenv("NAKAMA_SERVER_KEY")
	if c.ServerKey == "" {
		c.ServerKey = "dev-only-server-key"
	}
	fs.StringVar(&c.BalanceDir, "balance", filepath.Join("..", "balance"), "dossier balance/ (réglages lus par le module)")
	fs.IntVar(&c.Players, "players", 100, "joueurs simulés")
	fs.DurationVar(&c.Ramp, "ramp", time.Minute, "durée d'arrivée des joueurs, répartis régulièrement")
	fs.DurationVar(&c.Duration, "duration", 5*time.Minute, "durée de la mesure une fois tous les joueurs arrivés")
	fs.Uint64Var(&c.Seed, "seed", 1, "graine des tirages (identifiants d'appareil compris)")
	fs.StringVar(&c.CenterCell, "cell", "891f1d48a37ffff", "cellule H3 au centre de la zone de jeu")
	fs.IntVar(&c.CellRadius, "cell-radius", 3, "rayon, en cellules, de la zone de jeu")
	fs.Float64Var(&c.DeathRate, "death-rate", 0.08, "probabilité de mourir pendant un groupe")
	containers := fs.String("containers", "", "conteneurs à relever, libellé=nom séparés par des virgules (ex. nakama=unbot-nakama-1,postgres=unbot-postgres-1)")
	fs.DurationVar(&c.SampleEvery, "sample-every", 5*time.Second, "intervalle des relevés de docker stats")
	fs.StringVar(&c.Out, "out", "", "préfixe des fichiers de rapport (.md, .json)")
	fs.Float64Var(&c.MaxFailRate, "max-fail-rate", 0.001, "part maximale d'appels en échec pour tenir la charge")
	fs.DurationVar(&c.MaxP95, "max-p95", 200*time.Millisecond, "p95 maximal de chaque opération")
	fs.DurationVar(&c.MaxP99, "max-p99", time.Second, "p99 maximal de chaque opération")
	if err := fs.Parse(args); err != nil {
		return c, err
	}
	if *containers != "" {
		for pair := range strings.SplitSeq(*containers, ",") {
			label, name, ok := strings.Cut(pair, "=")
			if !ok || label == "" || name == "" {
				return c, fmt.Errorf("-containers : %q n'est pas libellé=nom", pair)
			}
			c.Containers[label] = name
		}
	}
	if c.Players < 1 || c.Duration <= 0 || c.Ramp < 0 || c.CellRadius < 0 || c.DeathRate < 0 || c.DeathRate > 1 {
		return c, errors.New("-players ≥ 1, -duration > 0, -ramp ≥ 0, -cell-radius ≥ 0 et 0 ≤ -death-rate ≤ 1")
	}
	return c, nil
}

// cells rend la zone de jeu : les cellules à moins de radius de center.
func cells(center string, radius int) ([]string, error) {
	cell := h3.CellFromString(center)
	if !cell.IsValid() {
		return nil, fmt.Errorf("cellule H3 invalide : %q", center)
	}
	disk, err := cell.GridDisk(radius)
	if err != nil {
		return nil, err
	}
	out := make([]string, len(disk))
	for i, c := range disk {
		out[i] = c.String()
	}
	return out, nil
}

// sleep attend d ou l'arrêt de ctx ; rend vrai si l'attente est allée à son terme.
func sleep(ctx context.Context, d time.Duration) bool {
	timer := time.NewTimer(d)
	defer timer.Stop()
	select {
	case <-ctx.Done():
		return false
	case <-timer.C:
		return true
	}
}

// Run lance le test et rend son rapport.
func Run(ctx context.Context, c Config) (*Report, error) {
	cfg, err := balance.Load(c.BalanceDir)
	if err != nil {
		return nil, err
	}
	game, err := NewGame(cfg)
	if err != nil {
		return nil, err
	}
	zone, err := cells(c.CenterCell, c.CellRadius)
	if err != nil {
		return nil, err
	}
	recorder := NewRecorder()
	transport := http.DefaultTransport.(*http.Transport).Clone()
	transport.MaxIdleConns, transport.MaxIdleConnsPerHost = c.Players, c.Players
	client := &Client{BaseURL: strings.TrimSuffix(c.URL, "/"), ServerKey: c.ServerKey,
		HTTP: &http.Client{Transport: transport, Timeout: 30 * time.Second}, Recorder: recorder}
	behavior := Behavior{Cells: zone, DeathRate: c.DeathRate, Sleep: sleep}

	start := time.Now()
	cpuBefore := processCPU()
	runCtx, cancel := context.WithDeadline(ctx, start.Add(c.Ramp+c.Duration))
	defer cancel()
	sampler := &Sampler{Containers: c.Containers, Every: c.SampleEvery}
	var wg sync.WaitGroup
	wg.Go(func() { sampler.Run(runCtx) })
	// Chaque test a ses propres comptes : le préfixe change avec l'heure de lancement.
	prefix := fmt.Sprintf("loadtest-%d-%d", c.Seed, start.Unix())
	for i := range c.Players {
		if c.Players > 1 && !sleep(runCtx, time.Until(start.Add(c.Ramp*time.Duration(i)/time.Duration(c.Players-1)))) {
			break
		}
		// Tirages reproductibles d'une simulation, sans rôle de sécurité.
		rng := rand.New(rand.NewPCG(c.Seed, uint64(i))) //nolint:gosec // voir ci-dessus
		player := &Player{Client: client, Game: game, Behavior: behavior, DeviceID: fmt.Sprintf("%s-%06d", prefix, i), RNG: rng}
		wg.Go(func() { player.Run(runCtx) })
	}
	wg.Wait()
	elapsed := time.Since(start)
	r := &Report{
		StartedAt: start.UTC().Format(time.RFC3339), URL: c.URL, Players: c.Players,
		RampS: c.Ramp.Seconds(), DurationS: c.Duration.Seconds(), ElapsedS: elapsed.Seconds(),
		Ops:       recorder.Snapshot(elapsed),
		Generator: Generator{HostCPUs: runtime.NumCPU(), CPUCores: (processCPU() - cpuBefore).Seconds() / elapsed.Seconds()},
	}
	r.PlayersOnline, r.Encounters = recorder.players, recorder.encounter
	r.Resources, r.ResourceErrors = sampler.Result()
	r.judge(c)
	return r, nil
}

// processCPU rend le temps processeur consommé par le générateur lui-même.
func processCPU() time.Duration {
	var usage syscall.Rusage
	if syscall.Getrusage(syscall.RUSAGE_SELF, &usage) != nil {
		return 0
	}
	return time.Duration(usage.Utime.Nano() + usage.Stime.Nano())
}

func main() {
	os.Exit(run(os.Args[1:], os.Getenv, os.Stdout, os.Stderr))
}

// run rend le code de sortie : 0 charge tenue, 1 charge non tenue, 2 usage ou panne.
func run(args []string, getenv func(string) string, stdout, stderr io.Writer) int {
	c, err := parseFlags(args, getenv)
	if err != nil {
		_, _ = fmt.Fprintln(stderr, err)
		return 2
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	report, err := Run(ctx, c)
	if err != nil {
		_, _ = fmt.Fprintln(stderr, err)
		return 2
	}
	markdown := report.Markdown()
	_, _ = io.WriteString(stdout, markdown)
	if c.Out != "" {
		data, _ := json.MarshalIndent(report, "", "  ")
		if err := errors.Join(os.WriteFile(c.Out+".md", []byte(markdown), 0o600), //nolint:gosec // chemin choisi par l'exploitant
			os.WriteFile(c.Out+".json", append(data, '\n'), 0o600)); err != nil { //nolint:gosec // idem
			_, _ = fmt.Fprintln(stderr, err)
			return 2
		}
	}
	if !report.Verdict.Held {
		return 1
	}
	return 0
}
