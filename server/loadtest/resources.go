package loadtest

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"os/exec"
	"sort"
	"strconv"
	"strings"
	"sync"
	"time"
)

// Usage résume la consommation d'un conteneur pendant la mesure, lue par « docker stats ».
type Usage struct {
	Name      string  `json:"name"`
	Samples   int     `json:"samples"`
	CPUMean   float64 `json:"cpu_mean_percent"` // 100 = un cœur entier
	CPUMax    float64 `json:"cpu_max_percent"`
	MemMaxMiB float64 `json:"mem_max_mib"`
}

// DockerStats rend la sortie de « docker stats --no-stream » au format JSON, une ligne
// par conteneur. Remplaçable par les tests.
var DockerStats = func(ctx context.Context, containers []string) ([]byte, error) {
	args := append([]string{"stats", "--no-stream", "--format", "{{json .}}"}, containers...)
	return exec.CommandContext(ctx, "docker", args...).Output() //nolint:gosec // noms de conteneurs donnés par l'exploitant
}

// Sampler relève périodiquement l'usage des conteneurs nommés.
type Sampler struct {
	Containers map[string]string // libellé du rapport → nom du conteneur
	Every      time.Duration

	mu     sync.Mutex
	usage  map[string]*Usage
	errors int
}

// Run relève jusqu'à l'arrêt de ctx.
func (s *Sampler) Run(ctx context.Context) {
	if len(s.Containers) == 0 {
		return
	}
	names := make([]string, 0, len(s.Containers))
	labels := map[string]string{}
	for label, name := range s.Containers {
		names = append(names, name)
		labels[name] = label
	}
	sort.Strings(names)
	for {
		out, err := DockerStats(ctx, names)
		if ctx.Err() != nil {
			return
		}
		s.add(out, err, labels)
		select {
		case <-ctx.Done():
			return
		case <-time.After(s.Every):
		}
	}
}

func (s *Sampler) add(out []byte, err error, labels map[string]string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.usage == nil {
		s.usage = map[string]*Usage{}
	}
	if err != nil {
		s.errors++
		return
	}
	scanner := bufio.NewScanner(bytes.NewReader(out))
	for scanner.Scan() {
		var line struct{ Name, CPUPerc, MemUsage string }
		if json.Unmarshal(scanner.Bytes(), &line) != nil {
			s.errors++
			continue
		}
		label, ok := labels[line.Name]
		cpu, cpuErr := strconv.ParseFloat(strings.TrimSuffix(line.CPUPerc, "%"), 64)
		mem, memErr := parseMiB(strings.TrimSpace(strings.Split(line.MemUsage, "/")[0]))
		if !ok || cpuErr != nil || memErr != nil {
			s.errors++
			continue
		}
		u := s.usage[label]
		if u == nil {
			u = &Usage{Name: label}
			s.usage[label] = u
		}
		u.CPUMean = (u.CPUMean*float64(u.Samples) + cpu) / float64(u.Samples+1)
		u.Samples++
		u.CPUMax, u.MemMaxMiB = max(u.CPUMax, cpu), max(u.MemMaxMiB, mem)
	}
}

// Result rend l'usage de chaque conteneur, trié par libellé, et le nombre de relevés
// illisibles.
func (s *Sampler) Result() ([]Usage, int) {
	s.mu.Lock()
	defer s.mu.Unlock()
	out := make([]Usage, 0, len(s.usage))
	for _, u := range s.usage {
		out = append(out, *u)
	}
	sort.Slice(out, func(i, j int) bool { return out[i].Name < out[j].Name })
	return out, s.errors
}

// parseMiB lit une taille de « docker stats » (« 512KiB », « 12.5MiB », « 1.2GiB »,
// « 300B ») en Mio.
func parseMiB(text string) (float64, error) {
	units := []struct {
		suffix string
		factor float64
	}{{"GiB", 1024}, {"MiB", 1}, {"KiB", 1.0 / 1024}, {"GB", 1e9 / (1 << 20)}, {"MB", 1e6 / (1 << 20)}, {"kB", 1e3 / (1 << 20)}, {"B", 1.0 / (1 << 20)}}
	for _, unit := range units {
		if number, found := strings.CutSuffix(text, unit.suffix); found {
			value, err := strconv.ParseFloat(number, 64)
			if err != nil {
				return 0, fmt.Errorf("taille illisible : %q", text)
			}
			return value * unit.factor, nil
		}
	}
	return 0, fmt.Errorf("taille sans unité : %q", text)
}
