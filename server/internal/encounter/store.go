package encounter

import (
	"context"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/cell"
	"github.com/davidgodefroid/unbot/server/internal/profile"
)

// Projections d'un joueur à refaire (colonne derived_pending.kind).
const (
	KindProfile    = "profile"     // copie de player_state dans le stockage Nakama
	KindWeekly     = "weekly"      // classement de la semaine
	KindBestStreak = "best_streak" // classement de la meilleure série
)

// Store est l'accès aux tables encounters, player_state, plausibility_flags et
// derived_pending.
type Store interface {
	// Tx lance fn dans une transaction : validée si fn rend nil, annulée sinon, et
	// l'erreur de fn est rendue. Rien de ce que fn écrit n'est visible avant la
	// validation.
	Tx(ctx context.Context, fn func(tx Tx) error) error
	// Overdue rend au plus limit rencontres encore « issued » et échues avant now, les
	// plus anciennes d'abord.
	Overdue(ctx context.Context, now time.Time, limit int) ([]string, error)
	// ClearCells efface la cellule des rencontres délivrées avant issuedBefore, et leur
	// composition, qui en dérive par le niveau de menace. Rend leur nombre.
	ClearCells(ctx context.Context, issuedBefore time.Time) (int64, error)
	// PendingUsers rend au plus limit joueurs qui ont des projections à refaire, ceux qui
	// attendent depuis le plus longtemps d'abord.
	PendingUsers(ctx context.Context, limit int) ([]string, error)
	// Derive applique les projections en attente du joueur, une application à la fois
	// par joueur : fn reçoit les projections demandées (aucune : fn n'est pas appelée) et
	// lit l'état courant ; elles ne sont retirées de la file que si fn rend nil. Une
	// projection demandée pendant que fn travaille reste dans la file.
	Derive(ctx context.Context, userID string, fn func(d Derivation) error) error
}

// Tx est une transaction ouverte par Store.Tx. Ordre des verrous, pour toutes les
// transactions : la rencontre (Encounter ou Issued avec lock), puis le joueur (Player),
// puis cell_state (Cells).
type Tx interface {
	// Encounter verrouille et rend la rencontre ; found est faux si elle n'existe pas.
	Encounter(id string) (record Record, found bool, err error)
	// Issued rend la rencontre « issued » du joueur, s'il en a une. Avec lock, elle est
	// verrouillée : l'appel attend la fin d'une transaction qui la règle, et ne la rend
	// que si elle est toujours « issued » ensuite.
	Issued(userID string, lock bool) (record Record, found bool, err error)
	// Player verrouille et rend l'état du joueur ; il le crée au premier appel (created).
	Player(userID string) (state *profile.State, created bool, err error)
	// SavePlayer écrit l'état du joueur.
	SavePlayer(state *profile.State) error
	// IssuedSince compte les rencontres délivrées au joueur après since.
	IssuedSince(userID string, since time.Time) (int, error)
	// Insert enregistre une rencontre délivrée.
	Insert(record Record) error
	// Close fait passer la rencontre de « issued » à status. result et at (l'instant de la
	// complétion) ne valent que pour « completed » ; cellKills note les kills ajoutés à
	// cell_state (0 : aucun). Une rencontre qui n'est plus « issued » est une erreur :
	// l'appelant la tient verrouillée et vient de lire son état.
	Close(id, status string, result []byte, at time.Time, cellKills int) error
	// Flag ajoute une ligne à plausibility_flags, datée de at, et compte celles du joueur
	// créées après since, celle-ci comprise.
	Flag(userID, rule string, detail []byte, at, since time.Time) (failures int, err error)
	// Enqueue note des projections du joueur à refaire après la validation.
	Enqueue(userID string, kinds ...string) error
	// Cells rend l'accès à cell_state dans cette transaction.
	Cells() cell.Store
}

// Derivation est ce qu'une application de projections voit (Store.Derive).
type Derivation interface {
	// Kinds rend les projections demandées, sans doublon.
	Kinds() []string
	// Read rend l'état courant du joueur (nil s'il n'en a pas) et la somme des points de
	// ses rencontres terminées depuis weekStart.
	Read(weekStart time.Time) (state *profile.State, weeklyPoints int64, err error)
}
