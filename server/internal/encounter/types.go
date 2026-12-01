// Package encounter porte les rencontres en solo (docs/spec.md, sections 5 et 6) : le RPC
// rpc_request_encounter délivre une graine et un groupe de robots, rpc_complete_encounter
// vérifie le résumé de combat avant de créditer score et expérience (docs/rpc.md).
//
// État de série. Le serveur tient la série du joueur dans son profil (profile.Stored) :
// robots détruits, score, groupes entièrement détruits, armes prêtées. « wave » vaut
// groupes détruits + 1 et le budget d'apparition reçoit ce même compteur, comme
// EncounterGenerator côté client. La série avance quand une rencontre est validée et
// retombe à zéro quand le joueur meurt, ou quand une rencontre délivrée n'est pas
// complétée : abandonnée (une nouvelle est demandée), expirée ou rejetée, elle termine
// la série comme une mort. Un joueur n'a donc qu'une rencontre « issued » à la fois.
//
// Ordre des écritures. Le profil fait foi : une rencontre y est réglée (créditée, ou
// abandonnée) dans la même écriture versionnée que son effet sur l'expérience et la
// série (profile.Stored.Settled). La table encounters suit, puis les classements et les
// kills de la cellule, que la complétion suivante ou la tâche de rétention rattrapent
// s'ils ont manqué. Après la validation de l'entrée, rien ne dépend plus de la connexion
// du client : le travail continue avec un contexte détaché de son annulation.
package encounter

import (
	"time"

	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// États d'une rencontre (colonne encounters.status).
const (
	StatusIssued    = "issued"
	StatusCompleted = "completed"
	StatusExpired   = "expired"
	StatusRejected  = "rejected"
)

// Composition est ce que la colonne encounters.composition garde d'une rencontre : de
// quoi vérifier le résumé de combat et recalculer le score. Aucune position, aucune
// surface, et pas le niveau de menace : c'est un hachage public de (cellule, période),
// qu'une série de rencontres suffirait à inverser. Le groupe lui-même dépend de la menace
// par son budget : la composition d'une rencontre qui avait une cellule est vidée avec
// elle après 24 h (Store.ClearCells).
type Composition struct {
	Robots  []spawn.Robot  `json:"robots"`
	Pickups []spawn.Pickup `json:"pickups"`
}

// Record est une ligne de la table encounters.
type Record struct {
	ID, UserID  string
	Cell        string // vide : localisation refusée, ou cellule effacée après 24 h
	Seed        uint64 // inférieure à 2^63
	Wave        int
	Composition Composition
	IssuedAt    time.Time
	ExpiresAt   time.Time
	Status      string
}
