package threat

import (
	"testing"
	"time"

	"github.com/uber/h3-go/v4"
)

const sampleCell = "891f1d48a37ffff" // cellule d'exemple de docs/rpc.md

func utc(value string) time.Time {
	t, err := time.Parse(time.RFC3339Nano, value)
	if err != nil {
		panic(err)
	}
	return t
}

func TestPeriodStartBounds(t *testing.T) {
	cases := map[string]string{
		"2026-12-01T12:00:00Z":           "2026-12-01T12:00:00Z",
		"2026-12-01T12:00:00.000000001Z": "2026-12-01T12:00:00Z",
		"2026-12-01T12:29:59.999999999Z": "2026-12-01T12:00:00Z",
		"2026-12-01T12:30:00Z":           "2026-12-01T12:30:00Z",
		"2026-12-01T12:59:59Z":           "2026-12-01T12:30:00Z",
		"2026-12-01T13:00:00Z":           "2026-12-01T13:00:00Z",
		"2026-12-31T23:59:59Z":           "2026-12-31T23:30:00Z",
		"2026-12-01T14:10:00+02:00":      "2026-12-01T12:00:00Z", // l'heure locale ne compte pas
		"2026-12-01T18:15:00+05:45":      "2026-12-01T12:30:00Z", // fuseau décalé de 45 minutes
		"1969-12-31T23:45:00Z":           "1969-12-31T23:30:00Z", // avant l'époque Unix
	}
	for in, want := range cases {
		got := PeriodStart(utc(in), 30*time.Minute)
		if !got.Equal(utc(want)) || got.Location() != time.UTC {
			t.Errorf("PeriodStart(%s) = %s, attendu %s en UTC", in, got.Format(time.RFC3339Nano), want)
		}
	}
}

// Valeurs figées : si ce test casse, la fonction de hachage a changé et la menace de
// toutes les cellules avec elle.
func TestHashIsStable(t *testing.T) {
	period := utc("2026-12-01T12:00:00Z")
	cases := []struct {
		cell   string
		period time.Time
		hash   uint64
		level  int
	}{
		{sampleCell, period, 0x727b28d477eea7e3, 1},
		{sampleCell, period.Add(30 * time.Minute), 0xc65fdfa197fcaa77, 5},
		{"891f1d48a33ffff", period, 0x488f2d06b189a6b6, 4},
	}
	for _, tc := range cases {
		hash, level := Hash(tc.cell, tc.period), Base(tc.cell, tc.period, 1, 5)
		if hash != tc.hash || level != tc.level {
			t.Errorf("{%q, %d} : hachage %#x, menace %d ; figé à %#x et %d",
				tc.cell, tc.period.Unix(), hash, level, tc.hash, tc.level)
		}
	}
}

func TestBaseDeterministicInRangeAndSpread(t *testing.T) {
	origin := h3.CellFromString(sampleCell)
	cells, err := origin.GridDisk(58) // 1 + 3 × 58 × 59 = 10 267 cellules voisines
	if err != nil || len(cells) < 10000 {
		t.Fatalf("GridDisk : %d cellules, %v", len(cells), err)
	}
	cells = cells[:10000]
	period := utc("2026-12-01T12:00:00Z")
	counts := map[int]int{}
	changed := 0
	for _, c := range cells {
		level := Base(c.String(), period, 1, 5)
		if level < 1 || level > 5 {
			t.Fatalf("cellule %s : menace %d hors de [1, 5]", c, level)
		}
		if again := Base(c.String(), period, 1, 5); again != level {
			t.Fatalf("cellule %s : %d puis %d pour la même période", c, level, again)
		}
		if Base(c.String(), period.Add(30*time.Minute), 1, 5) != level {
			changed++
		}
		counts[level]++
	}
	// Répartition uniforme attendue : 2 000 par niveau, écart type 40.
	for level := 1; level <= 5; level++ {
		if counts[level] < 1800 || counts[level] > 2200 {
			t.Errorf("niveau %d : %d cellules sur 10 000, attendu entre 1 800 et 2 200 (%v)", level, counts[level], counts)
		}
	}
	// D'une période à la suivante, 4 cellules sur 5 changent de menace en moyenne.
	if changed < 7700 || changed > 8300 {
		t.Errorf("%d cellules sur 10 000 changent de menace à la période suivante, attendu environ 8 000", changed)
	}
}

func TestBaseOtherBounds(t *testing.T) {
	period := utc("2026-12-01T12:00:00Z")
	if got := Base(sampleCell, period, 3, 3); got != 3 {
		t.Errorf("bornes [3, 3] : %d", got)
	}
	seen := map[int]bool{}
	for i := range 200 {
		seen[Base(sampleCell, period.Add(time.Duration(i)*30*time.Minute), 2, 4)] = true
	}
	if len(seen) != 3 || !seen[2] || !seen[3] || !seen[4] {
		t.Errorf("bornes [2, 4] sur 200 périodes : %v", seen)
	}
}

func TestWithBonus(t *testing.T) {
	cases := []struct{ base, kills, want int }{
		{3, 0, 3}, {3, 49, 3}, {3, 50, 3}, {3, 51, 4}, {3, 5000, 4},
		{4, 51, 5}, {5, 50, 5}, {5, 51, 5}, {1, 51, 2},
	}
	for _, tc := range cases {
		if got := WithBonus(tc.base, tc.kills, 50, 5); got != tc.want {
			t.Errorf("base %d, %d kills : %d, attendu %d", tc.base, tc.kills, got, tc.want)
		}
	}
}
