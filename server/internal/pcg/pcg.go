// Package pcg porte en Go le générateur de Game.Core (core/Runtime/Simulation/SeededRandom.cs) :
// PCG32 (PCG-XSH-RR 64/32, M. O'Neill, pcg-random.org). Le serveur compose les groupes de
// robots avec la même graine et les mêmes tirages que le client : toute différence avec la
// version C# est un défaut. Arithmétique entière seulement. Non cryptographique.
package pcg

const (
	multiplier    = 6364136223846793005
	defaultStream = 0xDA3E39CB94B95BDB
)

// Source est un générateur PCG32 : état de 64 bits, sortie de 32 bits.
type Source struct {
	state, increment uint64
}

// New crée un générateur sur le flux par défaut, comme « new SeededRandom(seed) ».
func New(seed uint64) *Source { return NewStream(seed, defaultStream) }

// NewStream crée un générateur sur un flux donné, comme « new SeededRandom(seed, stream) ».
func NewStream(seed, stream uint64) *Source {
	s := &Source{increment: stream<<1 | 1}
	s.Uint32()
	s.state += seed
	s.Uint32()
	return s
}

// Uint32 rend les 32 bits suivants (NextUInt).
func (s *Source) Uint32() uint32 {
	old := s.state
	s.state = old*multiplier + s.increment
	xorShifted := uint32(((old >> 18) ^ old) >> 27) //nolint:gosec // troncature voulue, comme en C#
	rotation := uint32(old >> 59)                   //nolint:gosec // 5 bits
	return xorShifted>>rotation | xorShifted<<(-rotation&31)
}

// IntRange rend un entier de [minInclusive, maxExclusive), sans biais, par rejet
// (NextInt). L'intervalle ne doit pas être vide.
func (s *Source) IntRange(minInclusive, maxExclusive int32) int32 {
	if maxExclusive <= minInclusive {
		panic("pcg: intervalle vide")
	}
	span := uint32(int64(maxExclusive) - int64(minInclusive)) //nolint:gosec // entre 1 et 2^32 − 1
	threshold := -span % span
	for {
		if value := s.Uint32(); value >= threshold {
			return int32(int64(minInclusive) + int64(value%span)) //nolint:gosec // dans l'intervalle demandé
		}
	}
}

// Float32 rend un réel de [0, 1) fait des 24 bits de poids fort (NextFloat) : toutes les
// valeurs sont exactes en simple précision.
func (s *Source) Float32() float32 {
	return float32(s.Uint32()>>8) * (1.0 / 16777216.0)
}
