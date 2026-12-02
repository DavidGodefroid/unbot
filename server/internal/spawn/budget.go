// Package spawn porte en Go la composition d'un groupe de robots de Game.Core
// (core/Runtime/Spawning : SpawnBudget, GroupComposer, EncounterGenerator). Le client hors
// connexion et le serveur doivent composer le même groupe pour la même graine : mêmes
// calculs, mêmes tirages, dans le même ordre. Toute différence avec la version C# est un
// défaut, à signaler plutôt qu'à corriger d'un seul côté.
package spawn

import (
	"fmt"
	"math/big"

	"github.com/davidgodefroid/unbot/server/internal/balance"
)

// TierFor rend le palier de surface (ADR 0001, point 11) : strictement sous la borne pour
// le premier palier, borne comprise pour les suivants, le dernier sans limite. La surface
// et les bornes sont comparées en simple précision, comme SpawnBudget.TierFor.
func TierFor(tiers []balance.AreaTier, playableAreaM2 float32) balance.AreaTier {
	last := len(tiers) - 1
	for i, tier := range tiers[:last] {
		if tier.MaxAreaM2 == nil {
			return tier
		}
		limit := float32(*tier.MaxAreaM2)
		if (i == 0 && playableAreaM2 < limit) || (i > 0 && playableAreaM2 <= limit) {
			return tier
		}
	}
	return tiers[last]
}

// Budget rend le budget d'apparition d'un groupe (annexe A) :
//
//	base × (1 + 0,15 × (menace − 1)) × (1 + 0,05 × min(niveau, 20))
//	     × (1 + 0,10 × min(groupes détruits dans la série, 10)) × (1 + 0,60 × (joueurs − 1))
//
// arrondi à l'entier inférieur. Le produit est calculé en rationnels exacts à partir des
// décimaux écrits dans balance/spawn.json, comme le « decimal » de SpawnBudget.Compute :
// un calcul en virgule flottante donnerait 62 au lieu de 63 dans deux cas (ADR 0002).
func Budget(f balance.BudgetFactors, base, threatLevel, playerLevel, groupsDestroyedInStreak, playerCount int) (int, error) {
	if threatLevel < 1 || playerLevel < 0 || groupsDestroyedInStreak < 0 || playerCount < 1 {
		return 0, fmt.Errorf("spawn: budget hors bornes (menace %d, niveau %d, groupes %d, joueurs %d)",
			threatLevel, playerLevel, groupsDestroyedInStreak, playerCount)
	}
	budget := big.NewRat(int64(base), 1)
	factor := func(coefficient balance.Decimal, count int) {
		f := new(big.Rat).Mul(coefficient.MustRat(), big.NewRat(int64(count), 1))
		budget.Mul(budget, f.Add(f, big.NewRat(1, 1)))
	}
	factor(f.PerThreatLevel, threatLevel-1)
	factor(f.PerPlayerLevel, min(playerLevel, f.PlayerLevelCap))
	factor(f.PerGroupInStreak, min(groupsDestroyedInStreak, f.GroupsInStreakCap))
	factor(f.PerExtraPlayer, playerCount-1)
	// Le budget est positif : la division entière est l'arrondi inférieur.
	floor := new(big.Int).Quo(budget.Num(), budget.Denom())
	if !floor.IsInt64() || floor.Int64() > int64(maxBudget) {
		return 0, fmt.Errorf("spawn: budget démesuré (%s)", floor)
	}
	return int(floor.Int64()), nil
}

// maxBudget borne le budget à la capacité d'un « int » C# : au-delà, les réglages sont aberrants.
const maxBudget = 1<<31 - 1
