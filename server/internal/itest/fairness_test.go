//go:build integration

package itest

import (
	"fmt"
	"strings"
	"testing"
	"time"
)

// Équité de la file des projections (derived_pending). Les joueurs sont posés en base
// sans passer par les RPC : compte, état, rencontres terminées cette semaine, lignes de
// file. Seul le rattrapage du module (une passe toutes les 15 s) les projette.

// fairPlayers sont des joueurs posés en base : n va de from à to, leurs identifiants
// commencent par prefix.
type fairPlayers struct {
	prefix   string
	from, to int
}

func (p fairPlayers) uuid() string {
	return `('` + p.prefix + `-0000-4000-8000-' || lpad(n::text, 12, '0'))::uuid`
}

func (p fairPlayers) series() string {
	return fmt.Sprintf("generate_series(%d, %d) AS n", p.from, p.to)
}

func (p fairPlayers) ids() string {
	return `SELECT ` + p.uuid() + ` FROM ` + p.series()
}

// firstPoints et secondPoints sont les points des deux rencontres du joueur n.
func firstPoints(n int) int  { return 100 + n%50 }
func secondPoints(n int) int { return 7 + n%13 }

const (
	firstPointsSQL  = `(100 + n % 50)`
	secondPointsSQL = `(7 + n % 13)`
)

// members rend les joueurs sous la forme qu'attend audit, avec leur total attendu.
func (p fairPlayers) members(points func(n int) int) []*member {
	out := make([]*member, 0, p.to-p.from+1)
	for n := p.from; n <= p.to; n++ {
		out = append(out, &member{session: &Session{UserID: fmt.Sprintf("%s-0000-4000-8000-%012d", p.prefix, n)}, total: points(n)})
	}
	return out
}

// seed crée les comptes, leur état et une première rencontre terminée. À la fin du test,
// tout est retiré : les classements sont partagés avec les tests suivants, qui lisent
// leurs premières pages.
func (p fairPlayers) seed(t *testing.T) {
	t.Helper()
	t.Cleanup(func() {
		ids := p.ids()
		if _, err := pg.SQL(`DELETE FROM leaderboard_record WHERE owner_id IN (` + ids + `);
			DELETE FROM storage WHERE user_id IN (` + ids + `);
			DELETE FROM derived_pending WHERE user_id IN (` + ids + `);
			DELETE FROM encounters WHERE user_id IN (` + ids + `);
			DELETE FROM player_state WHERE user_id IN (` + ids + `);
			DELETE FROM users WHERE id IN (` + ids + `)`); err != nil {
			t.Errorf("nettoyage des joueurs %s : %v", p.prefix, err)
		}
	})
	sqlExec(t, `INSERT INTO users (id, username) SELECT `+p.uuid()+`, 'file-`+p.prefix+`-' || n FROM `+p.series()+`;
		INSERT INTO player_state (user_id, xp, best_streak) SELECT `+p.uuid()+`, `+firstPointsSQL+`, `+firstPointsSQL+` FROM `+p.series()+`;
		`+p.play(firstPointsSQL))
}

// play rend le SQL d'une rencontre terminée maintenant, de points points, pour chaque joueur.
func (p fairPlayers) play(points string) string {
	return `INSERT INTO encounters (id, user_id, seed, wave, composition, expires_at, status, result, completed_at, cell_kills_applied)
		SELECT gen_random_uuid(), ` + p.uuid() + `, 1, 1, '{}', now(), 'completed',
			jsonb_build_object('output', jsonb_build_object('points', ` + points + `), 'kills', 0), now(), 0 FROM ` + p.series() + `;`
}

// enqueue rend le SQL des trois projections de chaque joueur, échues depuis age.
func (p fairPlayers) enqueue(age string) string {
	return `INSERT INTO derived_pending (user_id, kind, enqueued_at, next_attempt_at)
		SELECT ` + p.uuid() + `, k, now() - interval '` + age + `', now() - interval '` + age + `'
		FROM ` + p.series() + `, unnest(ARRAY['profile', 'weekly', 'best_streak']) AS k ORDER BY n;`
}

// waitEmpty attend que la file n'ait plus de ligne pour ces joueurs, au plus timeout.
func (p fairPlayers) waitEmpty(timeout time.Duration) error {
	return WaitFor(timeout, func() error {
		left, err := pg.SQL(`SELECT count(*) FROM derived_pending WHERE user_id IN (` + p.ids() + `)`)
		if err == nil && left != "0" {
			err = fmt.Errorf("%s projection(s) encore dans la file", left)
		}
		return err
	})
}

// exact : I3 (classement de la semaine = somme des points de la semaine), expérience,
// meilleure série et copie du profil valent le total attendu, une fois.
const exact = `xp IS DISTINCT FROM want OR completed_points IS DISTINCT FROM want OR weekly IS DISTINCT FROM completed_points
	OR best IS DISTINCT FROM want OR copy_xp IS DISTINCT FROM want`

func wantTotal(m *member) string { return fmt.Sprint(m.total) }

// runPrefix rend un préfixe d'identifiant propre à cette exécution.
func runPrefix(tag byte) string {
	return fmt.Sprintf("%c%07x", tag, uint32(time.Now().UnixNano())&0xfffffff)
}

// Équité de la file face aux échecs LENTS : la ligne de stockage du profil de chaque
// joueur de slow est verrouillée par une transaction de test, et chaque essai attend son
// délai (5 s). Les lignes de file de slow ne sont pas réclamées avant la mesure. Les deux
// sens :
//
//   - slow, 1 000 joueurs, est noté AVANT les 10 joueurs légitimes (lignes en tête de la
//     file, échues depuis une heure). Avant #102 : les 10 n'étaient pas appliqués après
//     7 minutes ;
//   - slow, 100 puis 1 000 joueurs, arrive en rafale APRÈS les 10, identifiants plus
//     grands. Avant #249 : les 10 étaient appliqués après 2 min 20 s pour 100 lignes.
//
// Dans les deux cas :
//
//   - les 10 sont appliqués en moins de 30 s, valeur exacte, pendant le verrou ;
//   - une fois le verrou levé, slow est rattrapé à la valeur exacte (classement de la
//     semaine = somme des points de la semaine), et rejouer toutes les projections ne
//     double rien.
func TestSlowFailuresDoNotDelayOtherProjectionsEndToEnd(t *testing.T) {
	prefix := runPrefix('5')
	slowFairness(t, fairPlayers{prefix, 1, 1000}, fairPlayers{prefix, 100001, 100010}, false)
}

func TestBurstOfSlowFailuresDoesNotDelayEarlierProjectionsEndToEnd(t *testing.T) {
	for _, size := range []int{100, 1000} {
		t.Run(fmt.Sprint(size), func(t *testing.T) {
			prefix := runPrefix('b')
			slowFairness(t, fairPlayers{prefix, 100001, 100000 + size}, fairPlayers{prefix, 1, 10}, true)
		})
	}
}

// slowFairness mesure le service de legit pendant que les projections de slow échouent
// lentement. legitFirst : les lignes de legit sont notées avant celles de slow ; sinon
// après, et celles de slow sont échues depuis une heure.
func slowFairness(t *testing.T, slow, legit fairPlayers, legitFirst bool) {
	awayFromBoundary()
	slow.seed(t)
	legit.seed(t)
	// Première projection de tous : crée la copie du profil que le verrou retiendra.
	sqlExec(t, slow.enqueue("1 minute")+legit.enqueue("1 minute"))
	if err := slow.waitEmpty(180 * time.Second); err != nil {
		t.Fatal(err)
	}
	if err := legit.waitEmpty(30 * time.Second); err != nil {
		t.Fatal(err)
	}
	audit(t, slow.members(firstPoints), "want", wantTotal, exact)
	audit(t, legit.members(firstPoints), "want", wantTotal, exact)
	if t.Failed() {
		t.FailNow()
	}

	const hold = 45 * time.Second
	size := slow.to - slow.from + 1
	released := holdLocks(t, `storage WHERE collection = 'profile' AND key = 'profile' AND user_id IN (`+slow.ids()+`)`, size, hold)
	locked := time.Now()
	order, queue := "avant", slow.enqueue("1 hour")+legit.enqueue("1 second")
	if legitFirst {
		order, queue = "après", legit.enqueue("1 second")+slow.enqueue("1 second")
	}
	// Seconde rencontre de chacun, puis les lignes de file dans l'ordre voulu.
	sqlExec(t, slow.play(secondPointsSQL)+legit.play(secondPointsSQL)+
		`UPDATE player_state SET xp = xp + `+strings.ReplaceAll(secondPointsSQL, "n", "s.n")+`, best_streak = xp + `+strings.ReplaceAll(secondPointsSQL, "n", "s.n")+`
		FROM (SELECT `+slow.uuid()+` AS id, n FROM `+slow.series()+` UNION ALL SELECT `+legit.uuid()+`, n FROM `+legit.series()+`) AS s
		WHERE player_state.user_id = s.id;
		`+queue)
	start := time.Now()
	err := legit.waitEmpty(30 * time.Second)
	took := time.Since(start)
	stuck := sqlExec(t, `SELECT count(DISTINCT user_id) FROM derived_pending WHERE user_id IN (`+slow.ids()+`)`)
	t.Logf("10 joueurs légitimes, %d en échec lent notés %s eux : file des 10 vidée en %v (%v) ; %s joueurs en échec encore dans la file",
		size, order, took.Round(100*time.Millisecond), err, stuck)
	if err != nil {
		t.Fatalf("les 10 joueurs légitimes ne sont pas appliqués en 30 s : %v", err)
	}
	both := func(n int) int { return firstPoints(n) + secondPoints(n) }
	audit(t, legit.members(both), "want", wantTotal, exact)
	// Le scénario tient : slow est toujours retenu par le verrou.
	if time.Since(locked) >= hold || stuck == "0" {
		t.Fatalf("verrou levé (%v) ou file des joueurs retenus vide (%s) avant la mesure", time.Since(locked), stuck)
	}
	if err := <-released; err != nil {
		t.Fatal(err)
	}
	start = time.Now()
	if err := slow.waitEmpty(240 * time.Second); err != nil {
		t.Fatalf("après le verrou : %v", err)
	}
	t.Logf("%d joueurs rattrapés %v après la levée du verrou", size, time.Since(start).Round(100*time.Millisecond))
	audit(t, slow.members(both), "want", wantTotal, exact)
	audit(t, legit.members(both), "want", wantTotal, exact)
	// Toutes les projections rejouées : même résultat, rien n'est doublé.
	sqlExec(t, slow.enqueue("1 second")+legit.enqueue("1 second"))
	if err := slow.waitEmpty(120 * time.Second); err != nil {
		t.Fatal(err)
	}
	if err := legit.waitEmpty(30 * time.Second); err != nil {
		t.Fatal(err)
	}
	audit(t, slow.members(both), "want", wantTotal, exact)
	audit(t, legit.members(both), "want", wantTotal, exact)
}

// Le même avec des échecs RAPIDES : 1 000 joueurs dont le compte a été supprimé hors du
// module ont des projections plus anciennes que celles de 10 joueurs légitimes. Les 10
// sont appliqués en moins de 30 s, et les 1 000 abandonnés (lignes retirées).
func TestFastFailuresDoNotDelayOtherProjectionsEndToEnd(t *testing.T) {
	awayFromBoundary()
	prefix := runPrefix('f')
	gone, legit := fairPlayers{prefix, 1, 1000}, fairPlayers{prefix, 100001, 100010}
	gone.seed(t)
	legit.seed(t)
	sqlExec(t, `DELETE FROM users WHERE id IN (`+gone.ids()+`);`+gone.enqueue("1 hour")+legit.enqueue("1 second"))
	start := time.Now()
	err := legit.waitEmpty(30 * time.Second)
	t.Logf("10 joueurs légitimes derrière 1 000 comptes supprimés : file vidée en %v (%v)", time.Since(start).Round(100*time.Millisecond), err)
	if err != nil {
		t.Fatal(err)
	}
	audit(t, legit.members(firstPoints), "want", wantTotal, exact)
	if err := gone.waitEmpty(60 * time.Second); err != nil {
		t.Fatalf("projections des comptes supprimés : %v", err)
	}
	if left := sqlExec(t, `SELECT (SELECT count(*) FROM player_state WHERE user_id IN (`+gone.ids()+`)) + (SELECT count(*) FROM encounters WHERE user_id IN (`+gone.ids()+`))`); left != "0" {
		t.Errorf("%s ligne(s) de jeu restent pour les comptes supprimés", left)
	}
}
