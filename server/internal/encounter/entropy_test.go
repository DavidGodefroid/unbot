package encounter

import (
	"crypto/rand"
	"math"
	"regexp"
	"strings"
	"testing"
)

func TestSeedFitsIn63BitsAndIDIsAUUID(t *testing.T) {
	// La graine tient sur 63 bits quelle que soit l'entropie, et ne se répète pas.
	if seed, err := newSeed(strings.NewReader(strings.Repeat("\xff", 8))); err != nil || seed != math.MaxInt64 {
		t.Errorf("graine %d, %v ; attendu 2^63 − 1", seed, err)
	}
	seeds, ids := map[uint64]bool{}, map[string]bool{}
	uuid := regexp.MustCompile(`^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$`)
	for range 200 {
		seed, err := newSeed(rand.Reader)
		id, idErr := newID(rand.Reader)
		if err != nil || idErr != nil || seed > math.MaxInt64 || !uuid.MatchString(id) {
			t.Fatalf("graine %d (%v), identifiant %q (%v)", seed, err, id, idErr)
		}
		seeds[seed], ids[id] = true, true
	}
	if len(seeds) != 200 || len(ids) != 200 {
		t.Errorf("%d graines et %d identifiants distincts sur 200 tirages", len(seeds), len(ids))
	}
	if _, err := newSeed(strings.NewReader("court")); err == nil {
		t.Error("source épuisée : la graine doit échouer")
	}
	if _, err := newID(strings.NewReader("court")); err == nil {
		t.Error("source épuisée : l'identifiant doit échouer")
	}
}
