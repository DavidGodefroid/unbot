//go:build integration

package itest

import (
	"fmt"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"
)

// credited dit si body est une sortie de rpc_complete_encounter qui porte ces points.
func credited(body string, points int) bool {
	return strings.Contains(body, fmt.Sprintf(`"points":%d,`, points)) && !strings.Contains(body, `"error"`)
}

// Critère a. Une coupure du client pendant rpc_complete_encounter ne perd ni ne double
// rien. 300 comptes ; la complétion honnête de chacun est abandonnée après 0,2 à 15 ms,
// puis rejouée, pour un tiers par deux rejeux simultanés. Chaque rejeu rend la sortie
// d'origine. En base, compte par compte : l'expérience vaut les points exactement une
// fois, la rencontre est « completed » avec son résultat, le classement de la semaine
// vaut la somme des points, la meilleure série aussi, et la cellule a reçu chaque kill
// une fois.
func TestInterruptedCompletionIsNeitherLostNorDoubledEndToEnd(t *testing.T) {
	cell := encounterCell(t, cellSettlement)
	awayFromBoundary()
	members := crowd(t, "coupure", crowdSize)
	askAll(t, members, cell)
	each(members, 12, func(i int, m *member) {
		timeout := 200*time.Microsecond + time.Duration(i)*50*time.Microsecond
		m.note = post(m.session, "rpc_complete_encounter", m.payload, timeout)
		replays := 1 + (1 - min(i%3, 1)) // deux rejeux simultanés pour un compte sur trois
		m.replies = make([]string, replays)
		var wg sync.WaitGroup
		for r := range m.replies {
			wg.Go(func() { m.replies[r] = rpcBody(m.session, "rpc_complete_encounter", m.payload) })
		}
		wg.Wait()
	})
	cut, kills := 0, 0
	for i, m := range members {
		for _, reply := range m.replies {
			if !credited(reply, m.points) {
				t.Errorf("compte n° %d : rejeu %q, attendu la sortie d'origine (%d points)", i, reply, m.points)
			}
		}
		if m.note == "" {
			cut++
		}
		kills += m.kills
	}
	t.Logf("%d comptes, %d requêtes coupées avant leur réponse", len(members), cut)
	if cut < len(members)/2 {
		t.Errorf("%d requêtes coupées sur %d : le test ne reproduit pas la coupure", cut, len(members))
	}
	drained(t, members)
	audit(t, members, "want_points, want_kills",
		func(m *member) string { return fmt.Sprintf("%d, %d", m.points, m.kills) },
		`xp IS DISTINCT FROM want_points OR total_kills IS DISTINCT FROM want_kills OR streak_kills IS DISTINCT FROM want_kills
		 OR streak_groups IS DISTINCT FROM 1 OR best_streak IS DISTINCT FROM want_points OR excluded
		 OR completed <> 1 OR completed_points <> want_points OR completed_kills <> want_kills OR cell_kills <> want_kills OR not_completed <> 0
		 OR weekly IS DISTINCT FROM want_points OR best IS DISTINCT FROM want_points
		 OR copy_xp IS DISTINCT FROM want_points OR copy_read <> 0 OR copy_write <> 0 OR flags <> 0`)
	// Contre-épreuve du contrôle lui-même : avec un point d'écart sur l'attendu (ce que
	// laisserait un crédit perdu ou doublé), les 300 comptes sont en défaut.
	if count, _ := faulty(t, members, "want_points", func(m *member) string { return strconv.Itoa(m.points + 1) },
		`weekly IS DISTINCT FROM want_points OR xp IS DISTINCT FROM want_points`); count != len(members) {
		t.Errorf("contre-épreuve : %d comptes en défaut sur %d, le contrôle en base ne voit pas un point d'écart", count, len(members))
	}
	// Kills de cellule exacts : chaque robot détruit compte une fois.
	if got := sqlExec(t, `SELECT sum(kills_in_period) FROM cell_state WHERE cell = '`+cell+`'`); got != strconv.Itoa(kills) {
		t.Errorf("kills de la cellule : %s, attendu %d", got, kills)
	}
	if lines := sqlExec(t, `SELECT count(*) FROM leaderboard_record WHERE owner_id IN (`+users(members)+`)`); lines != fmt.Sprint(2*len(members)) {
		t.Errorf("%s lignes de classement, attendu %d", lines, 2*len(members))
	}
}

// Critère b. Une complétion et la demande suivante qui se croisent : rpc_request_encounter
// part 0 à 4 ms après rpc_complete_encounter, sans attendre sa réponse, puis la rencontre
// suivante est jouée. 300 comptes. Aucun joueur honnête ne reçoit EXPIRED ni ne perd son
// crédit ou sa série ; aucune rencontre « completed » n'est écrasée ; le classement de la
// semaine vaut l'expérience de la semaine, exactement.
//
// Si la demande passe avant la complétion, elle redélivre la rencontre encore en cours :
// le client, qui vient de la terminer, redemande (docs/rpc.md).
func TestCompletionCrossingTheNextRequestEndToEnd(t *testing.T) {
	members := crowd(t, "croisement", crowdSize)
	askAll(t, members, "")
	redelivered := 0
	var mu sync.Mutex
	each(members, 12, func(i int, m *member) {
		first, firstPoints, firstKills := m.e, m.points, m.kills
		var completion, next string
		var wg sync.WaitGroup
		wg.Go(func() { completion = rpcBody(m.session, "rpc_complete_encounter", m.payload) })
		wg.Go(func() {
			time.Sleep(time.Duration(i%9) * 500 * time.Microsecond) // 0 à 4 ms
			next = rpcBody(m.session, "rpc_request_encounter", `{"playable_area_m2":12,"device_tier":"A"}`)
		})
		wg.Wait()
		if !credited(completion, firstPoints) {
			t.Errorf("compte n° %d : complétion %q, attendu %d points", i, completion, firstPoints)
			return
		}
		e, ok := parseIssued(next)
		if ok && e.id == first.id {
			// La demande a devancé la complétion : la rencontre terminée a été redélivrée.
			mu.Lock()
			redelivered++
			mu.Unlock()
			e, ok = parseIssued(rpcBody(m.session, "rpc_request_encounter", `{"playable_area_m2":12,"device_tier":"A"}`))
		}
		if !ok || e.id == first.id || e.out["wave"] != 2.0 {
			t.Errorf("compte n° %d : rencontre suivante %q (%v), attendu une nouvelle rencontre en vague 2", i, next, e.out)
			return
		}
		m.take(e, firstKills)
		m.total, m.kills = firstPoints+m.points, firstKills+m.kills
	})
	if t.Failed() {
		t.FailNow()
	}
	t.Logf("%d comptes, dont %d à qui la demande a redélivré la rencontre en cours de complétion", len(members), redelivered)
	age(t, members)
	each(members, 12, func(i int, m *member) {
		if reply := rpcBody(m.session, "rpc_complete_encounter", m.payload); !credited(reply, m.points) {
			t.Errorf("compte n° %d : seconde rencontre %q, attendu %d points (série conservée)", i, reply, m.points)
		}
	})
	drained(t, members)
	audit(t, members, "want_points, want_kills",
		func(m *member) string { return fmt.Sprintf("%d, %d", m.total, m.kills) },
		`xp IS DISTINCT FROM want_points OR total_kills IS DISTINCT FROM want_kills OR streak_kills IS DISTINCT FROM want_kills
		 OR streak_groups IS DISTINCT FROM 2 OR best_streak IS DISTINCT FROM want_points
		 OR completed <> 2 OR completed_points <> want_points OR not_completed <> 0
		 OR weekly IS DISTINCT FROM want_points OR weekly IS DISTINCT FROM xp OR best IS DISTINCT FROM want_points OR copy_xp IS DISTINCT FROM want_points`)
}

// Critère c. Un résumé falsifié coupé après 0,5 à 15 ms, puis un résumé honnête de la
// même rencontre. 300 comptes. La rencontre finit soit « rejected » sans aucun crédit,
// soit « completed » et créditée (si la requête coupée n'a jamais atteint le module) :
// jamais les deux, et jamais EXPIRED. La réponse du second appel suit l'état : ALREADY_COMPLETED
// pour une rencontre rejetée, la sortie pour une rencontre qu'il a créditée.
func TestForgedThenHonestSummaryOfTheSameEncounterEndToEnd(t *testing.T) {
	members := crowd(t, "faux-puis-vrai", crowdSize)
	askAll(t, members, "")
	each(members, 12, func(i int, m *member) {
		forged := strings.Replace(m.payload, `"shots_fired":`, `"shots_fired":0,"x":`, 1)
		timeout := 500*time.Microsecond + time.Duration(i)*48*time.Microsecond
		m.note = post(m.session, "rpc_complete_encounter", forged, timeout)
		m.replies = []string{rpcBody(m.session, "rpc_complete_encounter", m.payload)}
	})
	rejected, completed := 0, 0
	for i, m := range members {
		switch reply := m.replies[0]; {
		case strings.Contains(reply, `"code":"ALREADY_COMPLETED"`):
			rejected++
			m.total = 0
		case credited(reply, m.points):
			completed++
			m.total = m.points
		default:
			t.Errorf("compte n° %d : résumé honnête après le résumé falsifié : %q", i, reply)
		}
	}
	t.Logf("%d comptes : %d rencontres rejetées (résumé falsifié arrivé), %d créditées (requête coupée avant le module)", len(members), rejected, completed)
	if rejected < len(members)/2 {
		t.Errorf("%d rejets sur %d : le test ne reproduit pas l'attaque", rejected, len(members))
	}
	drained(t, members)
	// want_points vaut 0 pour une rencontre que la réponse dit rejetée : la base dit pareil.
	audit(t, members, "want_points, want_kills",
		func(m *member) string { return fmt.Sprintf("%d, %d", m.total, m.kills) },
		`xp IS DISTINCT FROM want_points OR completed_points <> want_points
		 OR (want_points = 0 AND (completed <> 0 OR not_completed <> 1 OR flags <> 1 OR total_kills <> 0 OR streak_kills <> 0
		 	OR weekly IS NOT NULL OR best IS NOT NULL OR copy_xp IS DISTINCT FROM 0))
		 OR (want_points > 0 AND (completed <> 1 OR not_completed <> 0 OR flags <> 0 OR total_kills <> want_kills
		 	OR weekly IS DISTINCT FROM want_points OR best IS DISTINCT FROM want_points OR copy_xp IS DISTINCT FROM want_points))`)
	if stray := sqlExec(t, `SELECT count(*) FROM encounters WHERE user_id IN (`+users(members)+`) AND (status IN ('expired', 'issued')
		OR (status = 'rejected') <> (result IS NULL))`); stray != "0" {
		t.Errorf("%s rencontre(s) expirée(s), en cours, rejetée(s) avec un résultat ou terminée(s) sans résultat", stray)
	}
}
