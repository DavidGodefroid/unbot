package module

import (
	"context"
	"sync"
	"testing"
	"time"
)

// Relecture, N7 : à l'arrêt, les règlements d'escouade en cours finissent avant la sortie,
// au plus jusqu'à la fin du délai de grâce.
func TestAwaitSettlements(t *testing.T) {
	settling := &sync.WaitGroup{}
	settling.Add(1)
	finished := false
	go func() {
		time.Sleep(50 * time.Millisecond)
		finished = true
		settling.Done()
	}()
	awaitSettlements(context.Background(), settling)
	if !finished {
		t.Error("arrêt avant la fin du règlement")
	}
	settling.Add(1) // jamais fini : le délai de grâce l'emporte
	ctx, cancel := context.WithTimeout(context.Background(), 20*time.Millisecond)
	defer cancel()
	start := time.Now()
	awaitSettlements(ctx, settling)
	if time.Since(start) > time.Second {
		t.Error("le délai de grâce doit borner l'attente")
	}
}
