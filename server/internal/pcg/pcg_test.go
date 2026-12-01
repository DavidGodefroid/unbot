package pcg

import (
	"math"
	"slices"
	"testing"
)

func take(s *Source, count int) []uint32 {
	values := make([]uint32, count)
	for i := range values {
		values[i] = s.Uint32()
	}
	return values
}

// Vecteurs de core/Tests~/SeededRandomTests.cs, repris tels quels.
func TestUint32MatchesCSharpVectors(t *testing.T) {
	// Sortie de pcg32-demo (pcg-c-basic) pour pcg32_srandom_r(&rng, 42u, 54u).
	reference := []uint32{0xa15c02b7, 0x7b47f409, 0xba1d3330, 0x83d2f293, 0xbfa4784b, 0xcbed606e}
	if got := take(NewStream(42, 54), 6); !slices.Equal(got, reference) {
		t.Errorf("flux 54, graine 42 : %x, attendu %x", got, reference)
	}
	frozen := []uint32{2022800520, 166774914, 1284835710, 4000574169}
	if got := take(New(1234567890123), 4); !slices.Equal(got, frozen) {
		t.Errorf("graine 1234567890123 : %d, attendu %d", got, frozen)
	}
	if slices.Equal(take(New(1), 8), take(New(2), 8)) || slices.Equal(take(New(1), 8), take(NewStream(1, 7), 8)) {
		t.Error("deux graines ou deux flux différents donnent la même suite")
	}
}

// Suites produites par SeededRandom (C#) le 2026-12-01, avec un programme jetable qui
// référence Game.Core : NextUInt, NextInt et NextFloat, graine sur 63 bits comprise.
func TestSequencesMatchCSharpReference(t *testing.T) {
	maxSeed := []uint32{2007988711, 896669436, 309338101, 3816471908}
	if got := take(New(math.MaxInt64), 4); !slices.Equal(got, maxSeed) {
		t.Errorf("graine 2^63 − 1 : %d, attendu %d", got, maxSeed)
	}
	ints := []struct {
		seed     uint64
		min, max int32
		want     []int32
	}{
		{99, -3, 4, []int32{3, -3, -2, 1, -1, -1, 0, 3, -1, 0, 1, -1}},
		{7, 0, 6, []int32{5, 1, 0, 4, 0, 5, 5, 2, 3, 0, 0, 3}},
		{11, math.MinInt32, math.MaxInt32, []int32{1660536309, -595215853, -296442229, -513038249}},
		// 2^31 + 1 valeurs : près d'un tirage sur deux est rejeté.
		{5, -1073741825, 1073741824, []int32{-533503265, -288606117, 712104543, -836572252, -238150227, -873981269}},
	}
	for _, tc := range ints {
		source := New(tc.seed)
		got := make([]int32, len(tc.want))
		for i := range got {
			got[i] = source.IntRange(tc.min, tc.max)
		}
		if !slices.Equal(got, tc.want) {
			t.Errorf("IntRange(%d, %d), graine %d : %d, attendu %d", tc.min, tc.max, tc.seed, got, tc.want)
		}
	}
	floatBits := []uint32{1059319999, 1063057031, 1053434442, 1051210832, 1037801856, 1052624230}
	source := New(3)
	for i, want := range floatBits {
		if got := math.Float32bits(source.Float32()); got != want {
			t.Errorf("Float32 n° %d, graine 3 : bits %d, attendu %d", i, got, want)
		}
	}
}

func TestIntRangeAndFloat32StayInBounds(t *testing.T) {
	source := New(99)
	for range 2000 {
		if v := source.IntRange(5, 12); v < 5 || v > 11 {
			t.Fatalf("IntRange(5, 12) = %d", v)
		}
		if v := source.IntRange(0, 1); v != 0 {
			t.Fatalf("IntRange(0, 1) = %d", v)
		}
		if f := source.Float32(); f < 0 || f >= 1 {
			t.Fatalf("Float32 = %v", f)
		}
	}
	defer func() {
		if recover() == nil {
			t.Error("un intervalle vide doit être refusé")
		}
	}()
	source.IntRange(3, 3)
}
