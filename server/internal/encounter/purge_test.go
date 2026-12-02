package encounter

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
)

// played donne à userID tout ce que le jeu peut garder d'un joueur : un état, une
// rencontre terminée avec sa cellule, une rencontre rejetée et son signalement, une
// rencontre en cours, des lignes de classement et une copie de profil.
func (f *fixture) played(t *testing.T, userID string) {
	t.Helper()
	if out := f.complete(t, userID, summaryJSON(f.issue(userID), "")); code(out) != "" {
		t.Fatalf("complétion : %v", out)
	}
	if out := f.complete(t, userID, forged(f.issue(userID))); code(out) != "IMPLAUSIBLE" {
		t.Fatalf("rejet : %v", out)
	}
	f.issue(userID)
}

// rowsOf compte ce que le stockage garde du joueur, table par table.
func (f *fixture) rowsOf(userID string) string {
	f.store.mu.Lock()
	defer f.store.mu.Unlock()
	encounters, flags, pending := 0, 0, 0
	for _, record := range f.store.records {
		if record.UserID == userID {
			encounters++
		}
	}
	for _, flagged := range f.store.flags {
		if flagged.userID == userID {
			flags++
		}
	}
	for _, row := range f.store.pending {
		if row.userID == userID {
			pending++
		}
	}
	_, state := f.store.players[userID]
	return fmt.Sprintf("état %v, %d rencontre(s), %d signalement(s), %d projection(s)", state, encounters, flags, pending)
}

const nothingLeft = "état false, 0 rencontre(s), 0 signalement(s), 0 projection(s)"

// Suppression d'un compte : rien ne survit, sauf les kills déjà comptés dans la cellule.
// Les données d'un autre joueur ne sont pas touchées, et recommencer ne change rien.
func TestPurgeLeavesNothingOfThePlayer(t *testing.T) {
	f := newFixture(t)
	f.played(t, player)
	f.played(t, otherUser)
	f.store.pending = append(f.store.pending, pendingRow{userID: player, kind: KindProfile})
	before := f.rowsOf(otherUser)
	if got := f.rowsOf(player); got != "état true, 3 rencontre(s), 1 signalement(s), 1 projection(s)" || f.boards.weekly[player] != 38 {
		t.Fatalf("avant la suppression : %s, classement %v", got, f.boards.weekly)
	}
	rows, err := f.Purge(context.Background(), player)
	if err != nil || rows != 6 || f.rowsOf(player) != nothingLeft {
		t.Fatalf("suppression : %d ligne(s), %v ; reste %s", rows, err, f.rowsOf(player))
	}
	if _, listed := f.boards.weekly[player]; listed || f.boards.best[player] != 0 {
		t.Errorf("lignes de classement après la suppression : %v / %v", f.boards.weekly, f.boards.best)
	}
	if f.store.kills[sampleCell] != 4 || f.rowsOf(otherUser) != before || f.boards.weekly[otherUser] != 38 {
		t.Errorf("après la suppression : %d kills dans la cellule, autre joueur %s", f.store.kills[sampleCell], f.rowsOf(otherUser))
	}
	if rows, err := f.Purge(context.Background(), player); err != nil || rows != 0 {
		t.Errorf("seconde suppression : %d ligne(s), %v", rows, err)
	}
	// Pannes : l'erreur remonte, et la suppression peut être refaite.
	f.played(t, player)
	f.store.fail["PurgePlayer"] = errBoom
	if _, err := f.Purge(context.Background(), player); !errors.Is(err, errBoom) || f.rowsOf(player) == nothingLeft {
		t.Errorf("panne de la base : %v, reste %s", err, f.rowsOf(player))
	}
	delete(f.store.fail, "PurgePlayer")
	f.boards.fail = errBoom
	if rows, err := f.Purge(context.Background(), player); !errors.Is(err, errBoom) || rows == 0 || f.rowsOf(player) != nothingLeft {
		t.Errorf("panne des classements : %d ligne(s), %v, reste %s", rows, err, f.rowsOf(player))
	}
	f.boards.fail = nil
	if _, err := f.Purge(context.Background(), player); err != nil || len(f.boards.weekly) != 1 {
		t.Errorf("reprise après la panne des classements : %v, %v", err, f.boards.weekly)
	}
}

// Nettoyage périodique : les joueurs dont le compte n'existe plus (suppression par la
// console ou l'API serveur, sans hook) sont effacés ; les autres ne sont pas touchés.
func TestPurgeOrphansRemovesPlayersWithoutAccount(t *testing.T) {
	f := newFixture(t)
	f.played(t, player)
	f.played(t, otherUser)
	const flaggedOnly, queuedOnly = "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222"
	f.store.flags = append(f.store.flags, flag{userID: flaggedOnly, rule: "kill_count"})
	f.store.pending = append(f.store.pending, pendingRow{userID: queuedOnly, kind: KindWeekly})
	if purged, err := f.PurgeOrphans(context.Background()); err != nil || purged != 0 {
		t.Fatalf("aucun compte supprimé : %d joueur(s) nettoyé(s), %v", purged, err)
	}
	f.store.gone = map[string]bool{player: true, flaggedOnly: true, queuedOnly: true}
	before := f.rowsOf(otherUser)
	purged, err := f.PurgeOrphans(context.Background())
	if err != nil || purged != 3 || f.rowsOf(player) != nothingLeft || f.rowsOf(flaggedOnly) != nothingLeft || f.rowsOf(queuedOnly) != nothingLeft {
		t.Errorf("nettoyage : %d joueur(s), %v ; reste %s / %s / %s", purged, err, f.rowsOf(player), f.rowsOf(flaggedOnly), f.rowsOf(queuedOnly))
	}
	if _, listed := f.boards.weekly[player]; listed || f.rowsOf(otherUser) != before || f.boards.weekly[otherUser] != 38 {
		t.Errorf("après le nettoyage : classements %v, autre joueur %s", f.boards.weekly, f.rowsOf(otherUser))
	}
	if purged, err := f.PurgeOrphans(context.Background()); err != nil || purged != 0 {
		t.Errorf("seconde passe : %d joueur(s), %v", purged, err)
	}
	// Pannes : la recherche, puis l'effacement d'un joueur, qui n'empêche pas les autres.
	f.store.fail["Orphans"] = errBoom
	if _, err := f.PurgeOrphans(context.Background()); !errors.Is(err, errBoom) {
		t.Errorf("recherche en panne : %v", err)
	}
	delete(f.store.fail, "Orphans")
	delete(f.store.gone, player) // lignes écrites avant la suppression du compte
	f.played(t, player)
	f.store.gone[player] = true
	f.store.fail["PurgePlayer"] = errBoom
	if purged, err := f.PurgeOrphans(context.Background()); !errors.Is(err, errBoom) || purged != 0 || !strings.Contains(err.Error(), player) {
		t.Errorf("effacement en panne : %d joueur(s), %v", purged, err)
	}
}

// Une projection dont le compte n'existe plus est abandonnée : sa ligne est retirée, rien
// n'est écrit dans Nakama, et tout ce que le jeu garde du joueur est effacé.
func TestProjectionOfADeletedAccountIsAbandonedAndPurges(t *testing.T) {
	f := newFixture(t)
	f.played(t, player)
	f.store.gone[player] = true
	f.store.pending = append(f.store.pending, pendingRow{userID: player, kind: KindProfile}, pendingRow{userID: player, kind: KindWeekly})
	writes, copies := f.boards.writes, len(f.mirror.objects)
	f.mirror.fail = errBoom // toute écriture de profil échouerait, comme sans compte dans Nakama
	if err := f.Project(context.Background(), player); err != nil || f.rowsOf(player) != nothingLeft {
		t.Fatalf("projection d'un compte supprimé : %v, reste %s", err, f.rowsOf(player))
	}
	// Seules écritures dans Nakama : le retrait des deux lignes de classement.
	_, weekly := f.boards.weekly[player]
	_, best := f.boards.best[player]
	if weekly || best || f.boards.writes != writes+2 || len(f.mirror.objects) != copies {
		t.Errorf("écritures dans Nakama pour un compte supprimé : classements %v / %v, %d écriture(s)", f.boards.weekly, f.boards.best, f.boards.writes-writes)
	}
	// Par le rattrapage, pour un joueur qui n'a plus qu'une ligne dans la file.
	f.store.pending = []pendingRow{{userID: player, kind: KindProfile}}
	if done, err := f.Drain(context.Background()); err != nil || done != 1 || len(f.store.pending) != 0 {
		t.Errorf("rattrapage d'un compte supprimé : %d joueur(s), %v, file %v", done, err, f.store.pending)
	}
	// Le nettoyage échoue : la ligne reste, repoussée, et sera reprise.
	f.store.pending = []pendingRow{{userID: player, kind: KindProfile}}
	f.store.fail["PurgePlayer"] = errBoom
	if err := f.Project(context.Background(), player); !errors.Is(err, errBoom) || len(f.store.pending) != 1 || f.store.pending[0].attempts != 1 {
		t.Errorf("nettoyage en panne : %v, file %+v", err, f.store.pending)
	}
}

// Le compte est supprimé pendant que la projection écrit : la relecture le voit, et ce
// que la projection vient d'inscrire aux classements est retiré avec le reste.
func TestAccountDeletedWhileProjectingLeavesNothing(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	var once sync.Once
	f.boards.beforeWrite = func() { once.Do(func() { f.store.mu.Lock(); f.store.gone[player] = true; f.store.mu.Unlock() }) }
	if out := f.complete(t, player, summaryJSON(id, "")); code(out) != "" {
		t.Fatalf("complétion : %v", out)
	}
	if f.rowsOf(player) != nothingLeft || len(f.boards.weekly) != 0 || len(f.boards.best) != 0 || len(f.warnings) != 0 {
		t.Errorf("après la suppression en pleine projection : %s, classements %v / %v, avertissements %q", f.rowsOf(player), f.boards.weekly, f.boards.best, f.warnings)
	}
}

// Même course, vue comme dans Nakama : sans compte, la copie du profil est refusée (clé
// étrangère du stockage), mais les lignes de classement, que rien ne retient, viennent
// d'être réinscrites. L'échec de l'écriture fait relire le compte : tout est retiré.
func TestAccountDeletedWhileProjectingRemovesRelistedBoardLines(t *testing.T) {
	f := newFixture(t)
	id := f.issue(player)
	f.Mirror = deletingMirror{f}
	if out := f.complete(t, player, summaryJSON(id, "")); code(out) != "" {
		t.Fatalf("complétion : %v", out)
	}
	if f.rowsOf(player) != nothingLeft || len(f.boards.weekly) != 0 || len(f.boards.best) != 0 || f.boards.writes != 4 || len(f.warnings) != 0 {
		t.Errorf("après la suppression en pleine écriture : %s, classements %v / %v, %d écriture(s), avertissements %q",
			f.rowsOf(player), f.boards.weekly, f.boards.best, f.boards.writes, f.warnings)
	}
	// Une écriture qui échoue pour un compte toujours là reste un échec à rattraper.
	g := newFixture(t)
	g.mirror.fail = errBoom
	g.complete(t, player, summaryJSON(g.issue(player), ""))
	if len(g.warnings) != 1 || len(g.store.pending) != 3 || g.boards.weekly[player] != 38 {
		t.Errorf("échec d'écriture, compte présent : avertissements %q, file %v, classement %v", g.warnings, g.store.pending, g.boards.weekly)
	}
}

// deletingMirror supprime le compte au moment d'écrire sa copie de profil, et refuse
// l'écriture comme le stockage de Nakama le fait pour un compte qui n'existe plus.
type deletingMirror struct{ f *fixture }

func (m deletingMirror) WriteProfile(_ context.Context, state *profile.State) error {
	m.f.store.mu.Lock()
	defer m.f.store.mu.Unlock()
	m.f.store.gone[state.UserID] = true
	return errors.New("storage_user_id_fkey (SQLSTATE 23503)")
}

// Équité : 520 joueurs dont la projection échoue à chaque passe sont en tête de la file ;
// les 5 joueurs légitimes derrière eux sont servis dès la première passe, et ceux qui
// échouent ne reviennent qu'à leur échéance, de plus en plus tard.
func TestFailingPlayersDoNotStarveTheOthers(t *testing.T) {
	f := newFixture(t)
	failing := map[string]bool{}
	for i := range 520 {
		userID := fmt.Sprintf("%08d-0000-4000-8000-000000000000", i)
		failing[userID] = true
		f.store.players[userID] = &profile.State{UserID: userID, XP: 1}
		f.store.pending = append(f.store.pending, pendingRow{userID: userID, kind: KindProfile})
	}
	legitimate := make([]string, 5)
	for i := range legitimate {
		legitimate[i] = fmt.Sprintf("%08d-1111-4111-8111-111111111111", i)
		f.store.players[legitimate[i]] = &profile.State{UserID: legitimate[i], XP: int64(100 + i)}
		f.store.pending = append(f.store.pending, pendingRow{userID: legitimate[i], kind: KindProfile})
	}
	f.Mirror = failingMirror{f.mirror, failing}
	done, err := f.Drain(context.Background())
	if err == nil || done != 5 || len(f.store.pending) != 520 {
		t.Fatalf("première passe : %d joueur(s) servis, %d ligne(s) restantes, erreur nulle %v", done, len(f.store.pending), err == nil)
	}
	for i, userID := range legitimate {
		if f.mirror.objects[userID].XP != int64(100+i) {
			t.Errorf("joueur légitime n° %d pas servi à la première passe : %+v", i, f.mirror.objects[userID])
		}
	}
	// Tout de suite après : personne n'est dû, la passe ne fait rien et ne coûte rien.
	if done, err := f.Drain(context.Background()); err != nil || done != 0 {
		t.Errorf("passe suivante, avant l'échéance : %d joueur(s), %v", done, err)
	}
	// Un joueur légitime qui arrive pendant que les 520 sont dus de nouveau est servi lui aussi.
	f.now = f.now.Add(15 * time.Second)
	f.store.pending = append(f.store.pending, pendingRow{userID: legitimate[0], kind: KindProfile})
	f.store.players[legitimate[0]].XP = 777
	if done, err := f.Drain(context.Background()); err == nil || done != 1 || f.mirror.objects[legitimate[0]].XP != 777 {
		t.Errorf("deuxième passe : %d joueur(s), copie %+v", done, f.mirror.objects[legitimate[0]])
	}
	// Reports croissants : 15 s, 30 s, puis 1 min ; plafond à 15 min.
	for _, step := range []struct {
		wait time.Duration
		due  bool
	}{{29 * time.Second, false}, {time.Second, true}, {59 * time.Second, false}, {time.Second, true}} {
		f.now = f.now.Add(step.wait)
		users, _ := f.store.PendingUsers(context.Background(), 1000, nil, false)
		if (len(users) == 520) != step.due || (len(users) == 0) == step.due {
			t.Fatalf("après %v de plus : %d joueur(s) dus, dus attendus %v", step.wait, len(users), step.due)
		}
		if step.due {
			_, _ = f.Drain(context.Background())
		}
	}
	f.store.pending[0].attempts = 30
	f.store.pending[0].next = f.now
	if _, err := f.store.Claim(context.Background(), f.store.pending[0].userID); err != nil || f.store.pending[0].next.Sub(f.now) != 15*time.Minute {
		t.Errorf("report plafonné : %v, %v", f.store.pending[0].next.Sub(f.now), err)
	}
}

// failingMirror refuse la copie du profil de certains joueurs.
type failingMirror struct {
	Mirror
	failing map[string]bool
}

func (m failingMirror) WriteProfile(ctx context.Context, state *profile.State) error {
	if m.failing[state.UserID] {
		return errBoom
	}
	return m.Mirror.WriteProfile(ctx, state)
}

// blockingMirror retient la copie du profil jusqu'à la fin du contexte de l'écriture,
// comme Nakama devant une ligne de stockage verrouillée.
type blockingMirror struct {
	started chan struct{}
	ended   chan error
}

func (m blockingMirror) WriteProfile(ctx context.Context, _ *profile.State) error {
	close(m.started)
	<-ctx.Done()
	m.ended <- ctx.Err()
	return ctx.Err()
}

// La réponse d'un RPC n'attend pas une projection qui traîne : elle part après
// projectWait, créditée ; la projection, elle, est abandonnée à projectTimeout, sa ligne
// reste dans la file, repoussée, et le rattrapage l'applique ensuite.
func TestAnswerDoesNotWaitForASlowProjection(t *testing.T) {
	f := newFixture(t)
	slow := blockingMirror{started: make(chan struct{}), ended: make(chan error, 1)}
	f.Mirror = slow
	id := f.issue(player)
	f.now = f.now.Add(2 * time.Second)
	start := time.Now()
	out, err := f.call(t, f.HandleCompleteEncounter, player, summaryJSON(id, ""))
	took := time.Since(start)
	if err != nil || show(out["points"]) != "38" || took < projectWait || took > projectWait+time.Second {
		t.Fatalf("complétion pendant une projection lente : %v, %v, après %v", out, err, took)
	}
	<-slow.started
	if f.state(player).XP != 38 || len(f.store.pending) != 3 {
		t.Errorf("après la réponse : état %+v, file %v", f.state(player), f.store.pending)
	}
	select {
	case err := <-slow.ended:
		if !errors.Is(err, context.DeadlineExceeded) || time.Since(start) < projectTimeout {
			t.Errorf("fin de la projection lente : %v après %v", err, time.Since(start))
		}
	case <-time.After(projectTimeout + 2*time.Second):
		t.Fatal("la projection lente n'a pas été abandonnée à projectTimeout")
	}
	f.Mirror = f.mirror
	f.now = f.now.Add(15 * time.Second)
	if done, err := f.Drain(context.Background()); err != nil || done != 1 || len(f.store.pending) != 0 || f.mirror.objects[player].XP != 38 || f.boards.weekly[player] != 38 {
		t.Errorf("rattrapage : %d joueur(s), %v, copie %+v, classement %v", done, err, f.mirror.objects[player], f.boards.weekly)
	}
}

// L'état change à chaque relecture : la projection s'arrête après quelques écritures et
// laisse sa ligne dans la file, plutôt que de tourner sans fin.
func TestProjectionGivesUpWhenTheStateKeepsChanging(t *testing.T) {
	f := newFixture(t)
	f.store.players[player] = &profile.State{UserID: player, BestStreak: 1}
	f.store.pending = []pendingRow{{userID: player, kind: KindBestStreak}}
	f.boards.beforeWrite = func() {
		f.store.mu.Lock()
		defer f.store.mu.Unlock()
		f.store.players[player].BestStreak++
	}
	if err := f.Project(context.Background(), player); !errors.Is(err, errUnstable) || len(f.store.pending) != 1 || f.boards.writes != projectRounds+1 {
		t.Errorf("état instable : %v, file %v, %d écriture(s)", err, f.store.pending, f.boards.writes)
	}
	// L'état se stabilise : la reprise écrit la valeur courante et retire la ligne.
	f.boards.beforeWrite = nil
	f.now = f.now.Add(15 * time.Second)
	if err := f.Project(context.Background(), player); err != nil || len(f.store.pending) != 0 || f.boards.best[player] != f.state(player).BestStreak {
		t.Errorf("reprise : %v, file %v, classement %v", err, f.store.pending, f.boards.best)
	}
	// Le retrait de la file échoue : l'erreur remonte, la ligne reste.
	f.store.pending = []pendingRow{{userID: player, kind: KindBestStreak}}
	f.store.fail["Release"] = errBoom
	if err := f.Project(context.Background(), player); !errors.Is(err, errBoom) || len(f.store.pending) != 1 {
		t.Errorf("retrait en panne : %v, file %v", err, f.store.pending)
	}
}
