package encounter

import (
	"context"
	"errors"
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
	// PendingUsers rend au plus limit joueurs qui ont des projections dues, hors ceux de
	// skip (moins si l'un d'eux a plusieurs lignes en tête), dans l'ordre où les servir : d'abord ceux dont aucune projection n'a encore été
	// réclamée (Failed faux), la projection la plus récente en tête ; puis les autres,
	// l'échéance la plus ancienne en tête.
	PendingUsers(ctx context.Context, limit int, skip []string) ([]Pending, error)
	// Claim réclame les projections dues du joueur : leur prochaine tentative est repoussée
	// d'un délai qui croît avec le nombre d'essais, et ce report est validé avant le
	// retour. Les lignes restent dans la file tant que Release ne les retire pas : si
	// l'application échoue ou si le serveur s'arrête, elles redeviennent dues d'elles-mêmes,
	// plus tard, sans retenir les projections des autres joueurs. Réclamation vide : rien
	// n'est dû.
	Claim(ctx context.Context, userID string) (Claim, error)
	// Snapshot lit en une requête, sans transaction ouverte, ce qu'une projection écrit :
	// l'état courant du joueur, la somme des points de ses rencontres terminées depuis
	// weekStart, et si son compte existe encore.
	Snapshot(ctx context.Context, userID string, weekStart time.Time) (Snapshot, error)
	// Release retire de la file les lignes d'une réclamation, et elles seules : une
	// projection demandée depuis reste.
	Release(ctx context.Context, claim Claim) error
	// PurgePlayer efface, en une transaction, tout ce que les tables du jeu gardent d'un
	// joueur : player_state, encounters, plausibility_flags, derived_pending. Les kills
	// déjà comptés dans cell_state restent : c'est un agrégat anonyme. Rend le nombre de
	// lignes effacées.
	PurgePlayer(ctx context.Context, userID string) (int64, error)
	// Orphans rend au plus limit joueurs qui ont des lignes dans ces tables et plus de
	// compte.
	Orphans(ctx context.Context, limit int) ([]string, error)
	// Export rend ce que ces tables gardent du joueur, et de lui seul : son état, ses
	// rencontres et ses signalements, les plus anciens d'abord.
	Export(ctx context.Context, userID string) (Export, error)
}

// Pending est un joueur qui a des projections dues (Store.PendingUsers).
type Pending struct {
	UserID string
	// Failed : une de ses projections a déjà été réclamée sans être retirée de la file.
	// Son application a échoué, ou n'a pas fini.
	Failed bool
}

// Claim désigne des lignes de derived_pending réclamées par Store.Claim.
type Claim struct {
	IDs   []int64
	Kinds []string // projections demandées, triées et sans doublon
}

// Snapshot est ce qu'une projection lit (Store.Snapshot).
type Snapshot struct {
	// AccountExists est faux quand le compte du joueur a été supprimé.
	AccountExists bool
	// State est nil si le joueur n'a pas d'état.
	State        *profile.State
	WeeklyPoints int64
}

// ErrOpenEncounter est rendue par Tx.Insert quand le joueur a déjà une rencontre « issued ».
var ErrOpenEncounter = errors.New("encounter: le joueur a déjà une rencontre en cours")

// Tx est une transaction ouverte par Store.Tx. Ordre des verrous, pour toutes les
// transactions : la rencontre (Encounter ou Issued avec lock), puis le joueur (Player),
// puis cell_state (Cells).
type Tx interface {
	// Encounter verrouille et rend la rencontre ; found est faux si elle n'existe pas. Avec
	// ownerID, la rencontre d'un autre joueur n'est ni rendue ni verrouillée : personne ne
	// peut tenir le verrou d'une rencontre qui n'est pas la sienne. ownerID vide (tâche de
	// rétention) : quel que soit son joueur.
	Encounter(id, ownerID string) (record Record, found bool, err error)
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
	// Insert enregistre une rencontre délivrée. ErrOpenEncounter : le joueur en a déjà une
	// « issued » (index unique encounters_one_issued_per_user) ; la transaction est alors
	// perdue, l'appelant repart d'une nouvelle.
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
