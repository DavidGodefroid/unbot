package loadtest

import (
	"context"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// La charge la plus haute relevée est gardée ; un fichier illisible donne 0.
func TestHostLoadKeepsThePeak(t *testing.T) {
	original := loadAvgPath
	defer func() { loadAvgPath = original }()
	loadAvgPath = filepath.Join(t.TempDir(), "loadavg")
	values := []string{"1.50 1.00 0.50 1/100 42", "6.25 2.00 1.00 2/100 43", "3.00 2.00 1.00 1/100 44"}
	if err := os.WriteFile(loadAvgPath, []byte(values[0]), 0o600); err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan float64)
	go func() { done <- hostLoad(ctx, 20*time.Millisecond) }()
	for _, value := range values[1:] {
		time.Sleep(60 * time.Millisecond)
		if err := os.WriteFile(loadAvgPath, []byte(value), 0o600); err != nil {
			t.Fatal(err)
		}
	}
	time.Sleep(60 * time.Millisecond)
	cancel()
	if peak := <-done; peak != 6.25 {
		t.Errorf("charge la plus haute : %v", peak)
	}
	loadAvgPath = filepath.Join(t.TempDir(), "absent")
	stopped, stop := context.WithCancel(context.Background())
	stop()
	if peak := hostLoad(stopped, time.Second); peak != 0 {
		t.Errorf("charge sans fichier : %v", peak)
	}
}

// Une charge supérieure au nombre de cœurs est signalée dans le rapport.
func TestReportFlagsASaturatedTestMachine(t *testing.T) {
	r := &Report{Generator: Generator{HostCPUs: 4, HostLoad1Max: 5.3, CPUCores: 0.012}}
	text := r.Markdown()
	for _, want := range []string{"4 cœurs, charge sur 1 min jusqu'à 5.30 ; générateur : 0.012 cœur", "**Machine de test saturée**"} {
		if !strings.Contains(text, want) {
			t.Errorf("%q absent de :\n%s", want, text)
		}
	}
	r.Generator.HostLoad1Max = 3.9
	if strings.Contains(r.Markdown(), "saturée") {
		t.Error("machine non saturée signalée")
	}
}
