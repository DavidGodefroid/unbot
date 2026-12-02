//go:build integration

package itest

import (
	"fmt"
	"net/http"
	"strconv"
	"strings"
	"testing"
	"time"
)

// holdLock ouvre une transaction de test qui verrouille la ligne rendue par
// « SELECT 1 FROM <from> FOR UPDATE » pendant hold, et attend qu'elle tienne le verrou.
// Le canal rendu reçoit la fin de la transaction.
func holdLock(t *testing.T, from string, hold time.Duration) <-chan error {
	t.Helper()
	return holdLocks(t, from, 1, hold)
}

// holdLocks est holdLock pour rows lignes.
func holdLocks(t *testing.T, from string, rows int, hold time.Duration) <-chan error {
	t.Helper()
	marker := fmt.Sprintf("pg_sleep(%d.%09d)", int(hold.Seconds()), time.Now().Nanosecond())
	released := make(chan error, 1)
	go func() {
		held, err := pg.SQL(`BEGIN; SELECT count(*) FROM (SELECT 1 FROM ` + from + ` FOR UPDATE) AS held; SELECT ` + marker + `; COMMIT;`)
		if fields := strings.Fields(held); err == nil && (len(fields) == 0 || fields[0] != strconv.Itoa(rows)) {
			err = fmt.Errorf("verrou sur %s : %q ligne(s), attendu %d", from, held, rows)
		}
		released <- err
	}()
	sleeping := func() error {
		count, err := pg.SQL(`SELECT count(*) FROM pg_stat_activity WHERE state = 'active' AND pid <> pg_backend_pid() AND query LIKE '%` + marker + `%'`)
		if err == nil && count != "1" {
			err = fmt.Errorf("la transaction de test ne tient pas encore son verrou")
		}
		return err
	}
	if err := WaitFor(10*time.Second, sleeping); err != nil {
		t.Fatal(err)
	}
	return released
}

// lockTable ouvre une transaction de test qui verrouille table en mode EXCLUSIVE : les
// lectures passent, toute écriture attend. La fonction rendue lève le verrou (la
// transaction est interrompue) et attend sa fin ; sinon il tombe au bout de hold.
func lockTable(t *testing.T, table string, hold time.Duration) (release func()) {
	t.Helper()
	marker := fmt.Sprintf("pg_sleep(%d.%09d)", int(hold.Seconds()), time.Now().Nanosecond())
	released := make(chan struct{})
	go func() {
		defer close(released)
		// Interrompue par release : l'erreur de psql est attendue.
		_, _ = pg.SQL(`BEGIN; LOCK TABLE ` + table + ` IN EXCLUSIVE MODE; SELECT ` + marker + `; COMMIT;`)
	}()
	activity := `FROM pg_stat_activity WHERE state = 'active' AND pid <> pg_backend_pid() AND query LIKE '%` + marker + `%'`
	sleeping := func() error {
		count, err := pg.SQL(`SELECT count(*) ` + activity)
		if err == nil && count != "1" {
			err = fmt.Errorf("la transaction de test ne tient pas encore son verrou sur %s", table)
		}
		return err
	}
	if err := WaitFor(10*time.Second, sleeping); err != nil {
		t.Fatal(err)
	}
	return func() {
		t.Helper()
		sqlExec(t, `SELECT pg_cancel_backend(pid) `+activity)
		<-released
	}
}

// Nakama ne rend pas la réponse d'un RPC qui a duré plus de dix secondes
// (socket.write_timeout_ms, valeur par défaut gardée par docker-compose.yml) : quand le
// module finit, la connexion est fermée sans réponse. Le délai de règlement du module
// (encounter.settleTimeout, 7 s) doit rester en dessous : au-delà, une transaction serait
// validée derrière une réponse que le client ne reçoit pas.
//
// Mesure : la ligne player_state d'un joueur est verrouillée par une transaction de test ;
// rpc_get_profile, qui la lit sous verrou sans délai propre, attend la fin du verrou. Après
// 9 s la réponse arrive ; après 11,5 s elle est perdue.
func TestNakamaDropsAnAnswerLaterThanTenSeconds(t *testing.T) {
	type measure struct {
		status int
		body   string
		err    error
		took   time.Duration
	}
	holds := []time.Duration{9 * time.Second, 11500 * time.Millisecond}
	results := make([]chan measure, len(holds))
	for i, hold := range holds {
		session := login(t, fmt.Sprint("coupure-", i))
		call(t, session, "rpc_get_profile", "")
		released := holdLock(t, `player_state WHERE user_id = '`+session.UserID+`'`, hold)
		results[i] = make(chan measure, 1)
		go func() {
			start := time.Now()
			status, body, err := nakama.RPC(session, "rpc_get_profile", "")
			if lockErr := <-released; lockErr != nil {
				err = lockErr
			}
			results[i] <- measure{status, body, err, time.Since(start)}
		}()
	}
	within, beyond := <-results[0], <-results[1]
	t.Logf("RPC retenu 9 s : statut %d, erreur %v, après %v", within.status, within.err, within.took.Round(100*time.Millisecond))
	t.Logf("RPC retenu 11,5 s : statut %d, erreur %v, après %v", beyond.status, beyond.err, beyond.took.Round(100*time.Millisecond))
	if within.err != nil || within.status != http.StatusOK || !strings.Contains(within.body, `"xp":0`) || within.took < 8*time.Second {
		t.Errorf("réponse après 9 s : %+v ; attendu le profil : encounter.settleTimeout (7 s) laisse sa réponse arriver", within)
	}
	if beyond.err == nil && beyond.status == http.StatusOK {
		t.Errorf("réponse après 11,5 s : %+v ; Nakama ne coupe plus à 10 s, revoir encounter.settleTimeout", beyond)
	}
}

// La réponse de rpc_complete_encounter n'attend pas les projections, et aucune
// transaction ni aucun verrou n'est tenu pendant que Nakama écrit. La ligne de stockage
// du profil d'un joueur est verrouillée 35 s par une transaction de test : l'écriture de
// sa copie de profil ne peut pas aboutir.
//
//   - sa complétion répond normalement, créditée, en moins de 2 s ;
//   - les autres comptes ne sont pas ralentis, et leurs projections sont appliquées ;
//   - sa projection reste dans la file, repoussée, puis est rattrapée une fois le verrou
//     relâché : classement et copie du profil à la valeur exacte.
func TestSlowProjectionDoesNotDelayTheAnswerEndToEnd(t *testing.T) {
	awayFromBoundary()
	members := crowd(t, "lent", 9)
	each(members, 9, func(_ int, m *member) { rpcBody(m.session, "rpc_get_profile", "") })
	drained(t, members)
	askAll(t, members, "")
	victim, others := members[0], members[1:]
	released := holdLock(t, `storage WHERE collection = 'profile' AND user_id = '`+victim.session.UserID+`'`, 35*time.Second)

	timed := func(m *member) (reply string, took time.Duration) {
		start := time.Now()
		reply = rpcBody(m.session, "rpc_complete_encounter", m.payload)
		return reply, time.Since(start)
	}
	reply, took := timed(victim)
	if !credited(reply, victim.points) || took >= 2*time.Second {
		t.Fatalf("complétion du joueur dont le stockage est verrouillé : %q après %v ; attendu %d points en moins de 2 s", reply, took, victim.points)
	}
	t.Logf("complétion du joueur verrouillé : %v", took.Round(time.Millisecond))
	each(others, 8, func(i int, m *member) {
		if reply, took := timed(m); !credited(reply, m.points) || took >= 2*time.Second {
			t.Errorf("compte n° %d, pendant le verrou : %q après %v", i+1, reply, took)
		}
	})
	drained(t, others)
	audit(t, others, "want_points", func(m *member) string { return strconv.Itoa(m.points) },
		`xp IS DISTINCT FROM want_points OR weekly IS DISTINCT FROM want_points OR best IS DISTINCT FROM want_points OR copy_xp IS DISTINCT FROM want_points`)
	// Le joueur verrouillé : crédité en base, projection en attente, rien d'écrit à moitié
	// qui le bloque. Il continue de jouer pendant le verrou.
	audit(t, members[:1], "want_points", func(m *member) string { return strconv.Itoa(m.points) },
		`xp IS DISTINCT FROM want_points OR completed <> 1 OR copy_xp IS DISTINCT FROM 0`)
	if pending := sqlExec(t, `SELECT count(*) FROM derived_pending WHERE user_id = '`+victim.session.UserID+`' AND attempts >= 1 AND next_attempt_at > now()`); pending != "3" {
		t.Errorf("%s projection(s) repoussée(s) pour le joueur verrouillé, attendu 3", pending)
	}
	start := time.Now()
	next, ok := parseIssued(rpcBody(victim.session, "rpc_request_encounter", smallRoom))
	if !ok || next.id == victim.e.id || time.Since(start) >= 2*time.Second {
		t.Errorf("demande suivante du joueur verrouillé : %v après %v", next.out, time.Since(start))
	}
	if err := <-released; err != nil {
		t.Fatal(err)
	}
	drained(t, members[:1])
	audit(t, members[:1], "want_points", func(m *member) string { return strconv.Itoa(m.points) },
		`xp IS DISTINCT FROM want_points OR weekly IS DISTINCT FROM want_points OR best IS DISTINCT FROM want_points OR copy_xp IS DISTINCT FROM want_points`)
}
