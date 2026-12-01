// Package threat calcule le niveau de menace d'une cellule pour une période
// (docs/spec.md, section 6). Fonctions pures et stables : deux joueurs, deux serveurs ou
// deux versions du module obtiennent la même valeur pour la même cellule et la même période.
package threat

import (
	"hash/fnv"
	"strconv"
	"time"
)

// PeriodStart rend le début de la période qui contient t. Les périodes sont comptées
// depuis l'époque Unix : quand period divise l'heure, elles sont alignées sur l'heure UTC
// (xx:00 et xx:30 pour 30 minutes).
func PeriodStart(t time.Time, period time.Duration) time.Time {
	seconds := int64(period / time.Second)
	unix := t.Unix()
	return time.Unix(unix-((unix%seconds)+seconds)%seconds, 0).UTC()
}

// Hash rend le hachage de (cellule, période) dont dérive la menace. Il ne doit jamais
// changer, sous peine de modifier la menace de toutes les cellules. Définition :
//
//  1. FNV-1a 64 bits des octets de « <cell>|<début de période en secondes Unix, décimal> »,
//     par exemple « 891f1d48a37ffff|1796126400 » ;
//  2. finaliseur 64 bits de MurmurHash3 (fmix64), qui répartit les bits de poids faible :
//     les index H3 voisins ne diffèrent que de quelques chiffres.
func Hash(cell string, periodStart time.Time) uint64 {
	h := fnv.New64a()
	_, _ = h.Write([]byte(cell + "|" + strconv.FormatInt(periodStart.Unix(), 10)))
	x := h.Sum64()
	x ^= x >> 33
	x *= 0xff51afd7ed558ccd
	x ^= x >> 33
	x *= 0xc4ceb9fe1a85ec53
	x ^= x >> 33
	return x
}

// Base rend le tirage déterministe de la menace dans [minLevel, maxLevel] :
// minLevel + Hash(cell, periodStart) mod (maxLevel − minLevel + 1).
func Base(cell string, periodStart time.Time, minLevel, maxLevel int) int {
	span := uint64(maxLevel - minLevel + 1)             //nolint:gosec // bornes validées au chargement de balance/
	return minLevel + int(Hash(cell, periodStart)%span) //nolint:gosec // reste inférieur à span
}

// WithBonus ajoute 1 à base, sans dépasser maxLevel, quand strictement plus de threshold
// robots ont été détruits dans la cellule pendant la période précédente.
func WithBonus(base, previousKills, threshold, maxLevel int) int {
	if previousKills > threshold {
		return min(base+1, maxLevel)
	}
	return base
}
