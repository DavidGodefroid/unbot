// Package progression calcule niveaux et déblocages à partir de l'expérience cumulée
// (docs/spec.md, annexe A). Fonctions pures : les valeurs viennent de
// balance/progression.json et balance/weapons.json.
package progression

import (
	"cmp"
	"slices"
)

// Table porte les règles de progression.
type Table struct {
	factor   int64
	maxLevel int
	unlocks  []unlock
}

type unlock struct {
	weapon string
	level  int
}

// New construit la table : passer du niveau n au niveau n+1 demande factor × n points,
// jusqu'à maxLevel. unlockLevels donne le niveau de déblocage de chaque arme.
func New(factor, maxLevel int, unlockLevels map[string]int) *Table {
	t := &Table{factor: int64(factor), maxLevel: maxLevel}
	for weapon, level := range unlockLevels {
		t.unlocks = append(t.unlocks, unlock{weapon, level})
	}
	slices.SortFunc(t.unlocks, func(a, b unlock) int {
		return cmp.Or(cmp.Compare(a.level, b.level), cmp.Compare(a.weapon, b.weapon))
	})
	return t
}

// MaxLevel rend le niveau maximal.
func (t *Table) MaxLevel() int { return t.maxLevel }

// TotalXP rend l'expérience cumulée nécessaire pour atteindre level :
// factor × (1 + 2 + … + (level − 1)). Un niveau hors bornes est ramené dans [1, maxLevel].
func (t *Table) TotalXP(level int) int64 {
	n := int64(min(max(level, 1), t.maxLevel))
	return t.factor * n * (n - 1) / 2
}

// Level rend le niveau atteint avec une expérience cumulée xp, de 1 à maxLevel.
func (t *Table) Level(xp int64) int {
	level := 1
	for level < t.maxLevel && xp >= t.TotalXP(level+1) {
		level++
	}
	return level
}

// NextLevelXP rend l'expérience cumulée à atteindre pour le niveau suivant ; ok est faux
// au niveau maximal.
func (t *Table) NextLevelXP(level int) (xp int64, ok bool) {
	if level >= t.maxLevel {
		return 0, false
	}
	return t.TotalXP(level + 1), true
}

// UnlockedWeapons rend les armes débloquées à level, par niveau de déblocage puis par nom.
func (t *Table) UnlockedWeapons(level int) []string {
	weapons := []string{}
	for _, u := range t.unlocks {
		if u.level <= level {
			weapons = append(weapons, u.weapon)
		}
	}
	return weapons
}
