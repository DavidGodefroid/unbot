//go:build integration

package itest

import (
	"fmt"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"
)

// Critère g. Exclusion après 3 rejets en 24 h, pendant qu'une projection du même compte
// est en cours. 120 comptes : deux résumés rejetés, puis une rencontre honnête dont la
// requête est coupée (son classement s'écrit côté serveur pendant la suite), puis, sans
// attendre, la rencontre suivante et un troisième résumé rejeté, qui exclut le compte.
// Les lignes de classement sont retirées et la projection de la rencontre honnête, qui a
// lu « pas exclu », ne les réinscrit pas. Pas de bannissement : l'expérience reste.
func TestExclusionIsNotUndoneByAConcurrentProjectionEndToEnd(t *testing.T) {
	members := crowd(t, "exclusion", 120)
	forge := func(m *member) string { return strings.Replace(m.payload, `"shots_fired":`, `"shots_fired":0,"x":`, 1) }
	for round := range 2 {
		askAll(t, members, "")
		each(members, 12, func(i int, m *member) {
			if reply := rpcBody(m.session, "rpc_complete_encounter", forge(m)); !strings.Contains(reply, `"code":"IMPLAUSIBLE"`) {
				t.Errorf("compte n° %d, rejet n° %d : %q", i, round+1, reply)
			}
		})
	}
	askAll(t, members, "")
	each(members, 12, func(i int, m *member) {
		honestPayload, points := m.payload, m.points
		post(m.session, "rpc_complete_encounter", honestPayload, 300*time.Microsecond+time.Duration(i)*60*time.Microsecond)
		// Sans attendre : la rencontre suivante. Si la complétion coupée n'a pas atteint le
		// module, c'est la même qui revient ; elle est alors rejouée, puis redemandée.
		next, ok := parseIssued(rpcBody(m.session, "rpc_request_encounter", smallRoom))
		if ok && next.id == m.e.id {
			if reply := rpcBody(m.session, "rpc_complete_encounter", honestPayload); !credited(reply, points) {
				t.Errorf("compte n° %d : rencontre honnête rejouée : %q", i, reply)
			}
			next, ok = parseIssued(rpcBody(m.session, "rpc_request_encounter", smallRoom))
		}
		if !ok || next.id == m.e.id {
			t.Errorf("compte n° %d : rencontre suivante : %v", i, next.out)
			return
		}
		m.total = points
		m.take(next, 0)
		if reply := rpcBody(m.session, "rpc_complete_encounter", forge(m)); !strings.Contains(reply, `"code":"IMPLAUSIBLE"`) {
			t.Errorf("compte n° %d, troisième rejet : %q", i, reply)
		}
	})
	if t.Failed() {
		t.FailNow()
	}
	drained(t, members)
	audit(t, members, "want_points", func(m *member) string { return strconv.Itoa(m.total) },
		`excluded IS DISTINCT FROM true OR xp IS DISTINCT FROM want_points OR flags <> 3 OR completed <> 1 OR completed_points <> want_points
		 OR weekly IS NOT NULL OR best IS NOT NULL OR copy_xp IS DISTINCT FROM want_points`)
	if lines := sqlExec(t, `SELECT count(*) FROM leaderboard_record WHERE owner_id IN (`+users(members)+`)`); lines != "0" {
		t.Errorf("%s ligne(s) de classement pour des comptes exclus", lines)
	}
	if copies := sqlExec(t, `SELECT count(*) FROM storage WHERE collection = 'profile' AND user_id IN (`+users(members)+`)
		AND (value->>'excluded_from_leaderboards')::boolean`); copies != fmt.Sprint(len(members)) {
		t.Errorf("%s copies de profil marquées exclues, attendu %d", copies, len(members))
	}
	// Un exclu qui rejoue honnêtement progresse, sans revenir aux classements.
	sample := members[:20]
	askAll(t, sample, "")
	each(sample, 12, func(i int, m *member) {
		if reply := rpcBody(m.session, "rpc_complete_encounter", m.payload); !credited(reply, m.points) {
			t.Errorf("compte exclu n° %d, rencontre honnête : %q", i, reply)
		}
		m.total += m.points
	})
	drained(t, sample)
	audit(t, sample, "want_points", func(m *member) string { return strconv.Itoa(m.total) },
		`excluded IS DISTINCT FROM true OR xp IS DISTINCT FROM want_points OR weekly IS NOT NULL OR best IS NOT NULL`)
	if !strings.Contains(nakama.Logs(), "compte "+members[0].session.UserID+" exclu des classements") {
		t.Error("exclusion absente du journal de Nakama")
	}
}

// Critère h. Le serveur est arrêté net (SIGKILL) au milieu de 300 complétions honnêtes :
// des transactions sont validées dont les classements ne sont pas encore écrits, et leurs
// projections sont restées dans derived_pending. Pendant l'arrêt, les dates d'une partie
// de ces rencontres sont posées une semaine plus tôt, comme si lundi 00:00 UTC était
// passé entre la validation et le rattrapage. Au redémarrage :
//
//   - chaque client rejoue sa complétion et reçoit sa sortie (d'origine, ou celle du
//     premier crédit si la transaction n'avait pas été validée) ;
//   - le rattrapage écrit la valeur exacte, jamais doublée : en base, l'expérience vaut
//     les points une fois, la meilleure série aussi, la cellule a chaque kill une fois ;
//   - le classement de la semaine vaut les points pour les rencontres de cette semaine,
//     et rien pour celles de la semaine passée : un rattrapage tardif ne crédite jamais
//     la mauvaise semaine.
func TestProjectionsSurviveAServerKillEndToEnd(t *testing.T) {
	cell := encounterCell(t, cellKill)
	awayFromBoundary()
	// L'arrêt doit tomber entre des validations et l'écriture de leurs classements. Laissée
	// au hasard, cette fenêtre ne dure que quelques millisecondes : environ 2 passages sur
	// 7 échouaient faute de 2 rencontres sans classement. Pendant la rafale,
	// leaderboard_record est donc verrouillé en écriture : chaque projection attend, et
	// l'arrêt part quand 40 complétions ont répondu. Les complétions, elles, n'écrivent pas
	// cette table. Si l'arrêt laisse malgré tout moins de 2 rencontres sans classement, on
	// recommence avec d'autres comptes, au plus 4 fois.
	var members, everyone []*member
	var strandedIDs []string
	for attempt := 1; len(strandedIDs) < 2; attempt++ {
		if attempt > 4 {
			t.Fatal("aucun arrêt n'est tombé entre une validation et l'écriture de son classement : le test ne reproduit pas la panne")
		}
		members = crowd(t, fmt.Sprint("arret-", attempt), crowdSize)
		everyone = append(everyone, members...)
		askAll(t, members, cell)
		release := lockTable(t, "leaderboard_record", 60*time.Second)
		var answered atomic.Int32
		var once sync.Once
		killed := make(chan error, 1)
		each(members, 48, func(_ int, m *member) {
			m.note = post(m.session, "rpc_complete_encounter", m.payload, 10*time.Second)
			if answered.Add(1) >= 40 {
				once.Do(func() { go func() { killed <- nakama.Kill() }() })
			}
		})
		if err := <-killed; err != nil {
			t.Fatal(err)
		}
		// Le serveur est arrêté, la base est intacte. Ce que l'arrêt a laissé :
		committed := sqlExec(t, `SELECT count(*) FROM encounters WHERE id IN (`+list(members, func(m *member) string { return "'" + m.e.id + "'" })+`) AND status = 'completed'`)
		// Validées, projection du classement encore dans la file, aucune ligne écrite.
		strandedIDs = strings.Fields(sqlExec(t, `SELECT e.id FROM encounters e WHERE e.user_id IN (`+users(members)+`) AND e.status = 'completed'
			AND EXISTS (SELECT 1 FROM derived_pending d WHERE d.user_id = e.user_id AND d.kind = 'weekly')
			AND NOT EXISTS (SELECT 1 FROM leaderboard_record r WHERE r.owner_id = e.user_id AND r.leaderboard_id = 'weekly') ORDER BY e.id`))
		release()
		t.Logf("arrêt n° %d : %s rencontres validées sur %d, dont %d sans leur classement (file non vidée)", attempt, committed, len(members), len(strandedIDs))
		if len(strandedIDs) < 2 {
			if err := nakama.Restart(); err != nil {
				t.Fatal(err)
			}
		}
	}
	members = everyone // les comptes des essais précédents sont vérifiés eux aussi
	// Dates posées : la moitié de ces rencontres ont été terminées la semaine dernière.
	lastWeek := map[string]bool{}
	for _, id := range strandedIDs[:len(strandedIDs)/2] {
		lastWeek[id] = true
	}
	quoted := make([]string, 0, len(lastWeek))
	for id := range lastWeek {
		quoted = append(quoted, "'"+id+"'")
	}
	sqlExec(t, `UPDATE encounters SET completed_at = completed_at - interval '7 days' WHERE id IN (`+strings.Join(quoted, ",")+`)`)

	if err := nakama.Restart(); err != nil {
		t.Fatal(err)
	}
	// Les sessions d'avant l'arrêt sont rouvertes, puis chaque client rejoue sa complétion.
	each(members, 16, func(i int, m *member) {
		session, err := nakama.Authenticate(m.device)
		if err != nil || session.UserID != m.session.UserID {
			t.Errorf("compte n° %d : reconnexion : %v", i, err)
			return
		}
		m.session = session
		if reply := rpcBody(m.session, "rpc_complete_encounter", m.payload); !credited(reply, m.points) {
			t.Errorf("compte n° %d : rejeu après le redémarrage : %q, attendu %d points", i, reply, m.points)
		}
	})
	drained(t, members)
	kills := 0
	for _, m := range members {
		kills += m.kills
	}
	audit(t, members, "want_points, want_kills, last_week",
		func(m *member) string { return fmt.Sprintf("%d, %d, %v", m.points, m.kills, lastWeek[m.e.id]) },
		`xp IS DISTINCT FROM want_points OR total_kills IS DISTINCT FROM want_kills OR best_streak IS DISTINCT FROM want_points
		 OR completed <> 1 OR completed_points <> want_points OR cell_kills <> want_kills OR not_completed <> 0
		 OR best IS DISTINCT FROM want_points OR copy_xp IS DISTINCT FROM want_points
		 OR (last_week AND weekly IS NOT NULL) OR (NOT last_week AND weekly IS DISTINCT FROM want_points)`)
	if got := sqlExec(t, `SELECT sum(kills_in_period) FROM cell_state WHERE cell = '`+cell+`'`); got != strconv.Itoa(kills) {
		t.Errorf("kills de la cellule : %s, attendu %d", got, kills)
	}
	// Une ligne de semaine par compte de cette semaine, aucune pour ceux de la semaine passée.
	if lines := sqlExec(t, `SELECT count(*) FROM leaderboard_record WHERE leaderboard_id = 'weekly' AND owner_id IN (`+users(members)+`)`); lines != fmt.Sprint(len(members)-len(lastWeek)) {
		t.Errorf("%s lignes de classement de la semaine, attendu %d", lines, len(members)-len(lastWeek))
	}
	// Rejouer encore toutes les projections ne change rien : ce sont des valeurs, pas des incréments.
	sqlExec(t, `INSERT INTO derived_pending (user_id, kind) SELECT u::uuid, k FROM unnest(ARRAY[`+users(members)+`]) AS u,
		unnest(ARRAY['weekly', 'best_streak', 'profile', 'weekly']) AS k`)
	drained(t, members)
	audit(t, members, "want_points, last_week",
		func(m *member) string { return fmt.Sprintf("%d, %v", m.points, lastWeek[m.e.id]) },
		`xp IS DISTINCT FROM want_points OR best IS DISTINCT FROM want_points OR copy_xp IS DISTINCT FROM want_points
		 OR (last_week AND weekly IS NOT NULL) OR (NOT last_week AND weekly IS DISTINCT FROM want_points)`)
}
