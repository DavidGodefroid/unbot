// Package encounter porte les rencontres en solo (docs/spec.md, sections 5 et 6) : le RPC
// rpc_request_encounter délivre une graine et un groupe de robots, rpc_complete_encounter
// vérifie le résumé de combat avant de créditer score et expérience (docs/rpc.md).
//
// La vérité est en SQL, une transaction par RPC. L'état du joueur (expérience, série en
// cours, armes prêtées, records, exclusion) est une ligne de player_state ; une rencontre
// est une ligne de encounters. Chaque RPC verrouille, toujours dans cet ordre, la
// rencontre (SELECT … FOR UPDATE) puis le joueur, décide, écrit tout et valide : il n'y a
// ni état intermédiaire observable, ni marqueur d'idempotence, ni réouverture. Une fois
// l'entrée validée, le travail ne suit plus la connexion du client (detach) ; si la
// transaction échoue, rien n'a changé et le rejeu de l'appel refait tout.
//
// Série. « wave » vaut groupes détruits + 1 et le budget d'apparition reçoit ce même
// compteur, comme EncounterGenerator côté client. La série se termine dans quatre cas
// seulement : un résumé accepté déclare la mort du joueur ; une rencontre « issued »
// arrive à échéance sans avoir été complétée (constaté par la tâche de rétention, par la
// demande suivante ou par une complétion tardive) ; un résumé est rejeté IMPLAUSIBLE ; une
// demande qui crée une rencontre porte « streak_ended » (mort hors connexion, ADR 0006).
// Ni une réponse perdue, ni une redemande, ni un résumé partiel ne la terminent.
//
// Limite assumée de la v1 (docs/spec.md, section 11). En solo, le serveur ne voit pas le
// combat : il ne sait pas combien de robots le client a pu placer, et « died » est
// déclaratif. Un résumé partiel ou vide avec « died: false » est donc accepté, et un
// client modifié peut garder sa série en taisant une mort. Les contrôles portent sur ce
// que le serveur peut borner : cadence, nombre de tirs, durée, armes disponibles. Seule
// garde : un résumé qui ne couvre pas toute la composition ne compte pas comme un groupe
// détruit, le budget du groupe suivant ne monte pas.
//
// Effets dérivés. Les classements Nakama et l'objet de profil du stockage Nakama sont des
// projections de ces tables (derive.go) : notées dans derived_pending par la transaction,
// appliquées après elle, hors de toute transaction, en recalculant la valeur courante,
// donc rejouables sans dommage. La réponse d'un RPC ne les attend qu'un court instant.
//
// Suppression du compte (purge.go). Quand Nakama supprime un compte, tout ce que ces
// tables gardent du joueur est effacé ; une projection qui trouve le compte disparu est
// abandonnée, et une tâche périodique reprend les joueurs sans compte.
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
	ID, UserID  string // UserID vide : rencontre d'escouade
	MatchID     string // match d'escouade (SettleSquad) ; écrit par Tx.InsertSquad seulement
	Cell        string // vide : localisation refusée, ou cellule effacée après 24 h
	Seed        uint64 // inférieure à 2^63
	Wave        int
	Composition Composition
	IssuedAt    time.Time
	ExpiresAt   time.Time
	Status      string
	Result      []byte // colonne result : nil tant que la rencontre n'est pas « completed »
	// DeviceTier est le niveau d'appareil déclaré à la demande (« A » à « D ») ; vide pour
	// une rencontre d'escouade ou d'avant la migration 0005. Une rencontre « D » n'entre
	// dans aucun classement (ADR 0016).
	DeviceTier string
}

// TierUnranked est le niveau d'appareil dont les rencontres n'entrent dans aucun
// classement : sans ARCore, sans couverture réelle (ADR 0016).
const TierUnranked = "D"
