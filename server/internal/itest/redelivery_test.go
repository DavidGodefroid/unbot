//go:build integration

package itest

import (
	"encoding/json"
	"fmt"
	"strings"
	"sync"
	"testing"
	"time"
)

const smallRoom = `{"playable_area_m2":12,"device_tier":"A"}`

// sniperSummary est un résumé honnête où chaque robot tombe au fusil de précision, au
// point faible (240 par balle, un tir toutes les 1429 ms) : possible seulement si l'arme
// est prêtée ou débloquée.
func sniperSummary(e issued) string {
	s := summary{EncounterID: e.id}
	for _, robot := range e.robots {
		s.ShotsFired += (robotHealth[robot.Type] + 239) / 240
		s.Kills = append(s.Kills, kill{RobotID: robot.RobotID, Weapon: "SNIPER_RIFLE", WeakPoint: true})
	}
	s.DurationMs = s.ShotsFired * 1500
	s.Kills[len(s.Kills)-1].AtMs = s.DurationMs
	data, _ := json.Marshal(s)
	return string(data)
}

// Critère d. La réponse de rpc_request_encounter se perd (requête coupée après 0,2 à
// 15 ms), trois fois de suite, et le client redemande. 300 comptes en pleine série, avec
// un fusil de précision prêté. La même rencontre est redélivrée ; la série et l'arme
// prêtée sont intactes ; le kill honnête à l'arme prêtée est accepté ; la limite de 30
// par heure n'a compté qu'une rencontre.
func TestLostRequestResponseRedeliversTheEncounterEndToEnd(t *testing.T) {
	members := crowd(t, "reponse-perdue", crowdSize)
	// Niveau 2 (pistolet seul), série de 6 robots et 2 groupes, fusil de précision prêté.
	sqlExec(t, `INSERT INTO player_state (user_id, xp, streak_kills, streak_score, streak_groups, loaned_weapons, best_streak, total_kills)
		SELECT u::uuid, 300, 6, 120, 2, '["SNIPER_RIFLE"]', 120, 6 FROM unnest(ARRAY[`+users(members)+`]) AS u`)
	each(members, 12, func(i int, m *member) {
		seen := map[string]bool{}
		for lost := range 3 {
			timeout := 200*time.Microsecond + time.Duration((i+lost*100)%300)*50*time.Microsecond
			if e, ok := parseIssued(post(m.session, "rpc_request_encounter", smallRoom, timeout)); ok {
				seen[e.id] = true // réponse arrivée malgré tout : elle doit être la même
			} else {
				m.total++ // réponse perdue
			}
		}
		e, ok := parseIssued(rpcBody(m.session, "rpc_request_encounter", smallRoom))
		if !ok || e.out["wave"] != 3.0 || len(seen) > 1 || (len(seen) == 1 && !seen[e.id]) {
			t.Errorf("compte n° %d : rencontre %v après trois réponses perdues, déjà vues %v ; attendu la même, en vague 3", i, e.out, seen)
			return
		}
		m.e = e
	})
	if t.Failed() {
		t.FailNow()
	}
	lost := 0
	for _, m := range members {
		lost += m.total
	}
	t.Logf("%d comptes, %d réponses de rpc_request_encounter perdues sur %d", len(members), lost, 3*len(members))
	if lost < len(members)/3 {
		t.Errorf("%d réponses perdues : le test ne reproduit pas la perte", lost)
	}
	// Une seule rencontre par compte, en cours ; état du joueur inchangé.
	intact := sqlExec(t, `SELECT count(*) FROM player_state p WHERE p.user_id IN (`+users(members)+`)
		AND xp = 300 AND streak_kills = 6 AND streak_score = 120 AND streak_groups = 2 AND loaned_weapons = '["SNIPER_RIFLE"]'
		AND (SELECT count(*) FILTER (WHERE status = 'issued') || '/' || count(*) FROM encounters e WHERE e.user_id = p.user_id) = '1/1'`)
	if intact != fmt.Sprint(len(members)) {
		t.Fatalf("%s comptes sur %d ont une seule rencontre, en cours, avec leur série et leur arme prêtée intactes", intact, len(members))
	}
	// Le kill honnête à l'arme prêtée est accepté, la série continue.
	age(t, members)
	each(members, 12, func(i int, m *member) {
		reply := rpcBody(m.session, "rpc_complete_encounter", sniperSummary(m.e))
		var out struct {
			Points     int     `json:"points"`
			Multiplier float64 `json:"multiplier"`
		}
		// La série continue : le multiplicateur part de 1 + 0,1 × 6 robots déjà détruits.
		want := 0
		for n, robot := range m.e.robots {
			want += (robotPoints[robot.Type]*(10+6+n) + 5) / 10
		}
		if json.Unmarshal([]byte(reply), &out) != nil || out.Points != want || strings.Contains(reply, `"error"`) {
			t.Errorf("compte n° %d : kills au fusil prêté : %q, attendu %d points", i, reply, want)
		}
		m.points, m.kills = out.Points, len(m.e.robots)
	})
	drained(t, members)
	audit(t, members, "want_points, want_kills",
		func(m *member) string { return fmt.Sprintf("%d, %d", m.points, m.kills) },
		`xp IS DISTINCT FROM 300 + want_points OR streak_kills IS DISTINCT FROM 6 + want_kills OR streak_groups IS DISTINCT FROM 3
		 OR total_kills IS DISTINCT FROM 6 + want_kills OR best_streak IS DISTINCT FROM 120 + want_points
		 OR completed <> 1 OR completed_points <> want_points OR not_completed <> 0 OR flags <> 0
		 OR weekly IS DISTINCT FROM want_points OR best IS DISTINCT FROM 120 + want_points`)
}

// Critère e. Des appels simultanés pour un même joueur. 60 demandes : une seule rencontre
// « issued », la même pour toutes. 100 complétions de la même rencontre, moitié d'un
// résumé honnête, moitié d'un autre : un seul crédit ; le résumé gagnant et ses rejeux
// reçoivent la sortie, les autres ALREADY_COMPLETED. Trois comptes à cette cadence, puis
// 300 comptes avec 6 demandes et 10 complétions simultanées chacun.
func TestSimultaneousCallsCreditOnceEndToEnd(t *testing.T) {
	run := func(label string, accounts, requests, completions, parallel int) {
		members := crowd(t, label, accounts)
		each(members, parallel, func(i int, m *member) {
			bodies := make([]string, requests)
			var wg sync.WaitGroup
			for r := range bodies {
				wg.Go(func() { bodies[r] = rpcBody(m.session, "rpc_request_encounter", smallRoom) })
			}
			wg.Wait()
			e, ok := parseIssued(bodies[0])
			for _, body := range bodies {
				if !ok || body != bodies[0] {
					t.Errorf("%s, compte n° %d : demandes simultanées aux réponses différentes : %q et %q", label, i, bodies[0], body)
					return
				}
			}
			m.take(e, 0)
		})
		if t.Failed() {
			t.FailNow()
		}
		if open := sqlExec(t, `SELECT count(*) FILTER (WHERE status = 'issued') || '/' || count(*) FROM encounters WHERE user_id IN (`+users(members)+`)`); open != fmt.Sprintf("%d/%d", accounts, accounts) {
			t.Fatalf("%s : %s rencontres en cours sur le total, attendu une par compte (%d)", label, open, accounts)
		}
		age(t, members)
		each(members, parallel, func(i int, m *member) {
			other := strings.Replace(m.payload, `"damage_taken":12`, `"damage_taken":13`, 1)
			bodies := make([]string, completions)
			var wg sync.WaitGroup
			for c := range bodies {
				wg.Go(func() { bodies[c] = rpcBody(m.session, "rpc_complete_encounter", []string{m.payload, other}[c%2]) })
			}
			wg.Wait()
			outputs, already := 0, 0
			for _, body := range bodies {
				switch {
				case credited(body, m.points):
					outputs++
				case strings.Contains(body, `"code":"ALREADY_COMPLETED"`):
					already++
				}
			}
			if outputs != completions/2 || already != completions/2 {
				t.Errorf("%s, compte n° %d : %d sorties et %d refus pour %d complétions simultanées\n%s", label, i, outputs, already, completions, strings.Join(bodies[:4], "\n"))
			}
		})
		drained(t, members)
		audit(t, members, "want_points, want_kills",
			func(m *member) string { return fmt.Sprintf("%d, %d", m.points, m.kills) },
			`xp IS DISTINCT FROM want_points OR total_kills IS DISTINCT FROM want_kills OR streak_kills IS DISTINCT FROM want_kills
			 OR completed <> 1 OR completed_points <> want_points OR not_completed <> 0
			 OR weekly IS DISTINCT FROM want_points OR best IS DISTINCT FROM want_points OR copy_xp IS DISTINCT FROM want_points`)
	}
	run("simultane-100", 3, 60, 100, 1)
	run("simultane-10", crowdSize, 6, 10, 8)
}

// Critère f. Ce qui termine une série, et ce qui ne la termine pas. 300 comptes jouent la
// même suite : un groupe entier (vague 1) ; une rencontre redemandée deux fois puis
// terminée par un résumé partiel (un robot, sans mourir) ; enfin une rencontre qui finit,
// selon le compte, par une mort déclarée, par une échéance (dates posées en base,
// constatée à la demande suivante) ou par un rejet.
//
// La redemande et le résumé partiel laissent la série en place, et le résumé partiel ne
// compte pas pour un groupe détruit : la rencontre suivante reste en vague 2. La mort,
// l'échéance et le rejet remettent la série à zéro : la suivante est en vague 1.
// L'échéance constatée par la tâche de rétention est vérifiée au démarrage du serveur
// (TestModuleLoadedAndPurgedAtStartup).
func TestWhatEndsAStreakEndToEnd(t *testing.T) {
	members := crowd(t, "serie", crowdSize)
	endings := []string{"mort", "échéance", "rejet"}
	askAll(t, members, "")
	each(members, 12, func(i int, m *member) {
		fail := func(step string, got any) { t.Errorf("compte n° %d (%s), %s : %v", i, endings[i%3], step, got) }
		// 1. Un groupe entier : la série avance.
		if reply := rpcBody(m.session, "rpc_complete_encounter", m.payload); !credited(reply, m.points) {
			fail("premier groupe", reply)
			return
		}
		m.total, m.kills = m.points, len(m.e.robots)
		// 2. Vague 2, redemandée deux fois : la même, rien ne bouge.
		second, ok := parseIssued(rpcBody(m.session, "rpc_request_encounter", smallRoom))
		for range 2 {
			again, _ := parseIssued(rpcBody(m.session, "rpc_request_encounter", smallRoom))
			if !ok || again.id != second.id || again.out["wave"] != 2.0 {
				fail("redemande", again.out)
				return
			}
		}
		// Résumé partiel : le premier robot seulement, sans mourir. Accepté, série gardée.
		first := second.robots[0]
		shots := (robotHealth[first.Type] + 39) / 40
		partial := fmt.Sprintf(`{"encounter_id":%q,"duration_ms":%d,"shots_fired":%d,"kills":[{"robot_id":%d,"weapon":"PISTOL","weak_point":true,"at_ms":0}]}`,
			second.id, shots*334, shots, first.RobotID)
		time.Sleep(time.Duration(shots*334-1900) * time.Millisecond) // durée ≤ temps écoulé + 2 s de tolérance
		partialPoints := (robotPoints[first.Type]*(10+m.kills) + 5) / 10
		if reply := rpcBody(m.session, "rpc_complete_encounter", partial); !credited(reply, partialPoints) {
			fail("résumé partiel", reply)
			return
		}
		m.total, m.kills = m.total+partialPoints, m.kills+1
		// 3. Toujours vague 2 : le groupe partiel n'a pas compté. Puis la fin de la série.
		third, ok := parseIssued(rpcBody(m.session, "rpc_request_encounter", smallRoom))
		if !ok || third.out["wave"] != 2.0 {
			fail("après le résumé partiel", third.out)
			return
		}
		switch endings[i%3] {
		case "mort":
			died := fmt.Sprintf(`{"encounter_id":%q,"duration_ms":0,"shots_fired":0,"died":true}`, third.id)
			if reply := rpcBody(m.session, "rpc_complete_encounter", died); !credited(reply, 0) {
				fail("mort", reply)
				return
			}
		case "échéance":
			if _, err := pg.SQL(`UPDATE encounters SET issued_at = now() - interval '61 minutes', expires_at = now() - interval '1 minute' WHERE id = '` + third.id + `'`); err != nil {
				fail("dates posées", err)
				return
			}
		case "rejet":
			forged := fmt.Sprintf(`{"encounter_id":%q,"duration_ms":0,"shots_fired":0,"kills":[{"robot_id":%d,"weapon":"PISTOL","at_ms":0}]}`, third.id, third.robots[0].RobotID)
			if reply := rpcBody(m.session, "rpc_complete_encounter", forged); !strings.Contains(reply, `"code":"IMPLAUSIBLE"`) {
				fail("rejet", reply)
				return
			}
		}
		// 4. La série est terminée : premier groupe d'une nouvelle série.
		fourth, ok := parseIssued(rpcBody(m.session, "rpc_request_encounter", smallRoom))
		if !ok || fourth.out["wave"] != 1.0 || fourth.id == third.id {
			fail("après la fin de la série", fourth.out)
		}
	})
	if t.Failed() {
		t.FailNow()
	}
	drained(t, members)
	// En base : série à zéro, expérience et record gardés ; la troisième rencontre dans
	// l'état de sa fin, la quatrième en cours.
	audit(t, members, "want_points, want_kills, ending",
		func(m *member) string {
			i := 0
			for members[i] != m {
				i++
			}
			return fmt.Sprintf("%d, %d, %d", m.total, m.kills, i%3)
		},
		`xp IS DISTINCT FROM want_points OR total_kills IS DISTINCT FROM want_kills OR streak_kills <> 0 OR streak_groups <> 0
		 OR best_streak IS DISTINCT FROM want_points OR weekly IS DISTINCT FROM want_points OR best IS DISTINCT FROM want_points
		 OR completed <> 2 + (ending = 0)::int OR not_completed <> 1 + (ending <> 0)::int OR flags <> (ending = 2)::int`)
	states := sqlExec(t, `SELECT status || ' ' || count(*) FROM encounters WHERE user_id IN (`+users(members)+`) GROUP BY status ORDER BY status`)
	if want := fmt.Sprintf("completed %d\nexpired %d\nissued %d\nrejected %d", 2*crowdSize+crowdSize/3, crowdSize/3, crowdSize, crowdSize/3); states != want {
		t.Errorf("états des rencontres : %q, attendu %q", states, want)
	}
}
