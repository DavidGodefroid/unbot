// Package encounter porte les rencontres en solo (docs/spec.md, sections 5 et 6) : le RPC
// rpc_request_encounter délivre une graine et un groupe de robots, rpc_complete_encounter
// vérifie le résumé de combat avant de créditer score et expérience (docs/rpc.md).
//
// État de série. Le serveur tient la série du joueur dans son profil (profile.Stored.Streak) :
// robots détruits, score, groupes entièrement détruits. « wave » vaut groupes détruits + 1
// et le budget d'apparition reçoit ce même compteur, comme EncounterGenerator côté client.
// La série avance quand une rencontre est validée et retombe à zéro quand le résumé
// déclare la mort du joueur ; une rencontre jamais terminée ne la change pas.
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
// quoi vérifier le résumé de combat et recalculer le score. Aucune position, aucune surface.
type Composition struct {
	ThreatLevel int            `json:"threat_level"`
	Robots      []spawn.Robot  `json:"robots"`
	Pickups     []spawn.Pickup `json:"pickups"`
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
