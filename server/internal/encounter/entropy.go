package encounter

import (
	"encoding/binary"
	"fmt"
	"io"
	"math"
)

// newSeed tire une graine de 63 bits dans une source cryptographique : elle reste exacte
// dans la colonne BIGINT et le client ne peut pas la prévoir.
func newSeed(entropy io.Reader) (uint64, error) {
	var raw [8]byte
	if _, err := io.ReadFull(entropy, raw[:]); err != nil {
		return 0, fmt.Errorf("encounter: tirage de la graine : %w", err)
	}
	return binary.BigEndian.Uint64(raw[:]) & math.MaxInt64, nil
}

// newID tire un identifiant de rencontre : UUID version 4 (RFC 9562).
func newID(entropy io.Reader) (string, error) {
	var raw [16]byte
	if _, err := io.ReadFull(entropy, raw[:]); err != nil {
		return "", fmt.Errorf("encounter: tirage de l'identifiant : %w", err)
	}
	raw[6] = raw[6]&0x0f | 0x40
	raw[8] = raw[8]&0x3f | 0x80
	return fmt.Sprintf("%x-%x-%x-%x-%x", raw[0:4], raw[4:6], raw[6:8], raw[8:10], raw[10:16]), nil
}
