package loadtest

import (
	"context"
	"errors"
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

func TestSamplerReadsDockerStats(t *testing.T) {
	// Le quatrième relevé arrête l'échantillonneur : son résultat, rendu après l'arrêt, est
	// ignoré. Trois relevés comptent donc, quelle que soit la charge de la machine (une
	// échéance de 200 ms n'en laissait parfois passer que deux sous -race).
	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()
	original, calls := DockerStats, 0
	DockerStats = func(_ context.Context, names []string) ([]byte, error) {
		if calls++; calls == 4 {
			cancel()
		}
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
	s := &Sampler{Containers: map[string]string{"nakama": "unbot-nakama-1", "postgres": "unbot-postgres-1"}, Every: 50 * time.Millisecond}
	s.Run(ctx)
	usage, errs := s.Result()
	if calls != 4 || len(usage) != 2 || errs != 4 {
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
