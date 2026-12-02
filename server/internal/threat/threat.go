// Package threat calcule le niveau de menace d'une cellule pour une période
// (docs/spec.md, section 6). Fonctions pures et stables : pour un même sel, deux joueurs,
// deux serveurs ou deux versions du module obtiennent la même valeur pour la même cellule
// et la même période.
package threat

import (
	"crypto/hmac"
	"crypto/sha256"
	"encoding/binary"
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

// Hash rend le hachage de (sel, cellule, période) dont dérive la menace (ADR 0013) : les
// 8 premiers octets, lus en gros-boutiste, de HMAC-SHA256 de clé salt sur les octets de
// « <cell>|<début de période en secondes Unix, décimal> », par exemple
// « 891f1d48a37ffff|1796126400 ».
//
// Le sel est un secret du serveur : sans lui, la graine, la vague et les points d'une
// rencontre ne désignent plus la cellule par sa menace. Pour un sel donné, le hachage ne
// doit jamais changer ; changer le sel change la menace de toutes les cellules.
func Hash(salt, cell string, periodStart time.Time) uint64 {
	mac := hmac.New(sha256.New, []byte(salt))
	_, _ = mac.Write([]byte(cell + "|" + strconv.FormatInt(periodStart.Unix(), 10)))
	return binary.BigEndian.Uint64(mac.Sum(nil))
}

// Base rend le tirage déterministe de la menace dans [minLevel, maxLevel] :
// minLevel + Hash(salt, cell, periodStart) mod (maxLevel − minLevel + 1).
func Base(salt, cell string, periodStart time.Time, minLevel, maxLevel int) int {
	span := uint64(maxLevel - minLevel + 1)                   //nolint:gosec // bornes validées au chargement de balance/
	return minLevel + int(Hash(salt, cell, periodStart)%span) //nolint:gosec // reste inférieur à span
}

// WithBonus ajoute 1 à base, sans dépasser maxLevel, quand strictement plus de threshold
// robots ont été détruits dans la cellule pendant la période précédente.
func WithBonus(base, previousKills, threshold, maxLevel int) int {
	if previousKills > threshold {
		return min(base+1, maxLevel)
	}
	return base
}
