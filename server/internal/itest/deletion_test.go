//go:build integration

package itest

import (
	"fmt"
	"strings"
	"sync"
	"testing"
	"time"
)

// leftovers compte tout ce que la base garde de ces comptes, table par table : comptes
// Nakama, état des joueurs, rencontres, signalements, file des projections, objets de
// stockage, lignes de classement.
func leftovers(t *testing.T, ids string) string {
	t.Helper()
	return sqlExec(t, `SELECT concat_ws(' ',
		(SELECT count(*) FROM users WHERE id IN (`+ids+`)), (SELECT count(*) FROM player_state WHERE user_id IN (`+ids+`)),
		(SELECT count(*) FROM encounters WHERE user_id IN (`+ids+`)), (SELECT count(*) FROM plausibility_flags WHERE user_id IN (`+ids+`)),
		(SELECT count(*) FROM derived_pending WHERE user_id IN (`+ids+`)), (SELECT count(*) FROM storage WHERE user_id IN (`+ids+`)),
		(SELECT count(*) FROM leaderboard_record WHERE owner_id IN (`+ids+`)))`)
}

const noLeftovers = "0 0 0 0 0 0 0"

// playAll fait jouer chaque compte : profil, une rencontre honnête terminée dans cell,
// un résumé rejeté, puis une rencontre laissée en cours. total reçoit les points crédités.
func playAll(t *testing.T, members []*member, cell string) {
	t.Helper()
	each(members, 16, func(_ int, m *member) { rpcBody(m.session, "rpc_get_profile", "") })
	askAll(t, members, cell)
	each(members, 16, func(i int, m *member) {
		if reply := rpcBody(m.session, "rpc_complete_encounter", m.payload); !credited(reply, m.points) {
			t.Errorf("compte n° %d : %q", i, reply)
		}
		m.total = m.points
	})
	askAll(t, members, cell)
	each(members, 16, func(i int, m *member) {
		forgedPayload := strings.Replace(m.payload, `"shots_fired":`, `"shots_fired":0,"x":`, 1)
		if reply := rpcBody(m.session, "rpc_complete_encounter", forgedPayload); !strings.Contains(reply, `"code":"IMPLAUSIBLE"`) {
			t.Errorf("compte n° %d, résumé rejeté : %q", i, reply)
		}
	})
	askAll(t, members, cell)
	if t.Failed() {
		t.FailNow()
	}
	drained(t, members)
}

// B1 (a). 20 comptes qui ont joué sont supprimés par l'API client (DELETE /v2/account).
// Avant : chacun a un état, trois rencontres (dont une avec sa cellule et une en cours),
// un signalement, des projections en attente, un objet de profil et deux lignes de
// classement. Dès la réponse de la suppression : plus rien, nulle part. Les kills déjà
// comptés dans la cellule restent (agrégat anonyme), et la session ne sert plus à rien.
//
// Chaque compte appelle tous les RPC avec son ancien jeton juste après sa suppression.
// Nakama 3.42.0 refuse ce jeton (401) s'il a été émis avant la seconde de la suppression,
// et l'accepte sinon (voir deleted_session_test.go) : les cinq premiers comptes rouvrent
// leur session juste avant de se supprimer, pour que le module ait à refuser lui-même.
// Les deux réponses sont admises ; ce qui est exigé, c'est qu'aucun RPC ne serve le
// compte supprimé, ne tombe en panne, ni n'écrive quoi que ce soit, même un instant.
func TestAccountDeletionLeavesNothingEndToEnd(t *testing.T) {
	awayFromBoundary()
	cell := encounterCell(t, cellDeletion)
	members := crowd(t, "suppression", 20)
	playAll(t, members, cell)
	// Projections en attente, repoussées : la suppression doit les retirer aussi.
	sqlExec(t, `INSERT INTO derived_pending (user_id, kind, attempts, next_attempt_at)
		SELECT u::uuid, k, 3, now() + interval '1 hour' FROM unnest(ARRAY[`+users(members)+`]) AS u, unnest(ARRAY['profile', 'weekly', 'best_streak']) AS k`)
	if before := leftovers(t, users(members)); before != "20 20 60 20 60 20 40" {
		t.Fatalf("avant la suppression : %q, attendu 20 comptes, 20 états, 60 rencontres, 20 signalements, 60 projections, 20 profils, 40 lignes de classement", before)
	}
	kills := sqlExec(t, `SELECT sum(kills_in_period) FROM cell_state WHERE cell = '`+cell+`'`)
	// Toute écriture pour ces comptes à partir d'ici est un défaut : les projections posées
	// ci-dessus ne sont dues que dans une heure, et la suppression ne fait qu'effacer.
	writes := watchWrites(t, members)
	var mu sync.Mutex
	verdicts := map[string]int{}
	each(members, 8, func(i int, m *member) {
		if i < 5 {
			session, err := nakama.Authenticate(m.device)
			if err != nil || session.UserID != m.session.UserID {
				t.Errorf("compte n° %d, nouvelle session : %v", i, err)
				return
			}
			m.session = session
		}
		if err := nakama.DeleteAccount(m.session); err != nil {
			t.Errorf("compte n° %d : %v", i, err)
			return
		}
		for _, c := range afterDeletionCalls {
			payload := c.payload
			if c.id == "rpc_complete_encounter" {
				payload = m.payload
			}
			v, body := verdict(m.session, c.id, payload)
			mu.Lock()
			verdicts[v]++
			mu.Unlock()
			if v != "401" && v != "UNAUTHENTICATED" {
				t.Errorf("compte n° %d, %s avec la session du compte supprimé : %s, %s", i, c.id, v, body)
			}
		}
	})
	t.Logf("appels avec la session d'un compte supprimé : %v", verdicts)
	if after := leftovers(t, users(members)); after != noLeftovers {
		t.Errorf("après la suppression : %q (comptes, états, rencontres, signalements, projections, stockage, classements), attendu aucune ligne", after)
	}
	if got := sqlExec(t, `SELECT sum(kills_in_period) FROM cell_state WHERE cell = '`+cell+`'`); got != kills || kills == "" || kills == "0" {
		t.Errorf("kills de la cellule : %s après la suppression, %s avant", got, kills)
	}
	// Par compte : 1 état, 3 rencontres, 1 signalement, 3 projections.
	if !strings.Contains(nakama.Logs(), "compte supprimé : 8 ligne(s) de données de jeu effacée(s)") {
		t.Error("nettoyage de 8 lignes par compte absent du journal de Nakama")
	}
	// Une projection lancée par un appel servi à tort s'écrirait dans la seconde.
	time.Sleep(2 * time.Second)
	if after := leftovers(t, users(members)); after != noLeftovers {
		t.Errorf("après les appels refusés : %q", after)
	}
	if written := writes(); written != "" {
		t.Errorf("écritures pour des comptes supprimés, par table : %s", written)
	}
}

// B1 (b). 5 comptes disparaissent sans que le module en soit prévenu (suppression par la
// console de Nakama ou l'API serveur : la ligne de users part, le stockage avec elle),
// avec une rencontre en cours échue. La projection que l'expiration note pour eux ne peut
// plus s'écrire : avant, elle échouait à chaque passe sur storage_user_id_fkey, sans fin.
// Elle est abandonnée à la première passe du rattrapage, et les données du joueur effacées.
func TestProjectionOfADeletedAccountIsAbandonedEndToEnd(t *testing.T) {
	members := crowd(t, "abandon", 5)
	each(members, 5, func(_ int, m *member) { rpcBody(m.session, "rpc_get_profile", "") })
	askAll(t, members, "")
	drained(t, members)
	ids := users(members)
	sqlExec(t, `UPDATE encounters SET issued_at = issued_at - interval '2 hours', expires_at = expires_at - interval '2 hours' WHERE user_id IN (`+ids+`);
		DELETE FROM users WHERE id IN (`+ids+`)`)
	if left := leftovers(t, ids); left != "0 5 5 0 0 0 0" {
		t.Fatalf("après la suppression hors module : %q, attendu 5 états et 5 rencontres orphelins", left)
	}
	logged := len(nakama.Logs())
	sqlExec(t, `INSERT INTO derived_pending (user_id, kind) SELECT u::uuid, 'profile' FROM unnest(ARRAY[`+ids+`]) AS u`)
	start := time.Now()
	drained(t, members)
	// Une passe toutes les 15 s : la première a suffi.
	if took := time.Since(start); took > 20*time.Second {
		t.Errorf("file vidée après %v : plus d'une passe de rattrapage", took)
	}
	if left := leftovers(t, ids); left != noLeftovers {
		t.Errorf("après la passe de rattrapage : %q, attendu aucune ligne", left)
	}
	if logs := nakama.Logs()[logged:]; strings.Contains(logs, "storage_user_id_fkey") || strings.Contains(logs, "23503") {
		t.Error("le journal porte encore une violation de clé étrangère du stockage pour un compte supprimé")
	}
}

// B1 (c). 520 projections de joueurs sans compte sont en tête de la file, devant celles
// de 5 comptes vivants. Avant, chaque passe prenait les 500 premières, échouait, et les 5
// comptes vivants n'étaient jamais servis. Les 5 sont appliquées dès la première passe, et
// les 520 lignes orphelines ont disparu avec elle.
func TestOrphanedProjectionsDoNotStarveLivePlayersEndToEnd(t *testing.T) {
	members := crowd(t, "famine", 5)
	each(members, 5, func(_ int, m *member) { rpcBody(m.session, "rpc_get_profile", "") })
	drained(t, members)
	ids := users(members)
	orphans := `SELECT ('0f0f0f0f-0000-4000-8000-' || lpad(n::text, 12, '0'))::uuid FROM generate_series(1, 520) AS n`
	sqlExec(t, `UPDATE player_state SET xp = 1234, best_streak = 777 WHERE user_id IN (`+ids+`);
		INSERT INTO derived_pending (user_id, kind, enqueued_at, next_attempt_at) SELECT u, 'profile', now() - interval '1 hour', now() - interval '1 hour' FROM (`+orphans+`) AS o(u);
		INSERT INTO derived_pending (user_id, kind) SELECT u::uuid, k FROM unnest(ARRAY[`+ids+`]) AS u, unnest(ARRAY['profile', 'best_streak']) AS k`)
	start := time.Now()
	drained(t, members)
	took := time.Since(start)
	// Les 5, jamais tentées et plus récentes, passent avant les orphelines ; celles-ci
	// partent dans la même passe, juste après.
	orphansGone := func() error {
		left, err := pg.SQL(`SELECT count(*) FROM derived_pending WHERE user_id IN (` + orphans + `)`)
		if err == nil && left != "0" {
			err = fmt.Errorf("%s projection(s) orpheline(s) encore dans la file", left)
		}
		return err
	}
	if err := WaitFor(max(20*time.Second-took, 0), orphansGone); err != nil || took > 20*time.Second {
		t.Errorf("5 comptes servis après %v ; %v ; attendu la file vide dès la première passe (15 s au plus)", took, err)
	}
	took = time.Since(start)
	audit(t, members, "want_xp, want_best", func(*member) string { return "1234, 777" },
		`copy_xp IS DISTINCT FROM want_xp OR best IS DISTINCT FROM want_best`)
	t.Logf("520 projections orphelines et 5 légitimes servies en %v", took.Round(100*time.Millisecond))
}

// B1, course. 40 comptes suppriment leur compte PENDANT que leur complétion est en cours.
// Quel que soit l'ordre (crédit puis suppression, suppression puis complétion refusée, ou
// les deux mêlés), l'état final est propre : plus aucune ligne de ces comptes, et chaque
// complétion a reçu une réponse du contrat ou un refus de session, jamais une panne.
func TestAccountDeletedDuringCompletionEndToEnd(t *testing.T) {
	members := crowd(t, "course", 40)
	each(members, 16, func(_ int, m *member) { rpcBody(m.session, "rpc_get_profile", "") })
	askAll(t, members, encounterCell(t, cellDeletionDuringCompletion))
	var mu sync.Mutex
	outcomes := map[string]int{}
	each(members, 20, func(i int, m *member) {
		var wg sync.WaitGroup
		var reply string
		wg.Go(func() { reply = rpcBody(m.session, "rpc_complete_encounter", m.payload) })
		time.Sleep(time.Duration(i%10) * 400 * time.Microsecond)
		if err := nakama.DeleteAccount(m.session); err != nil {
			t.Errorf("compte n° %d : %v", i, err)
		}
		wg.Wait()
		outcome := "autre : " + reply
		switch {
		case credited(reply, m.points):
			outcome = "créditée"
		case strings.Contains(reply, `"code":"NOT_FOUND"`):
			outcome = "rencontre déjà effacée"
		case strings.Contains(reply, "statut 401"), strings.Contains(reply, `"code":"UNAUTHENTICATED"`):
			// Refusée par Nakama, ou par le module quand Nakama accepte encore le jeton.
			outcome = "session refusée"
		}
		mu.Lock()
		outcomes[outcome]++
		mu.Unlock()
	})
	t.Logf("complétions pendant la suppression : %v", outcomes)
	if outcomes["créditée"]+outcomes["rencontre déjà effacée"]+outcomes["session refusée"] != len(members) {
		t.Errorf("réponses inattendues pendant la suppression : %v", outcomes)
	}
	// Ce qu'une complétion validée après le nettoyage aurait réécrit est repris par sa
	// propre projection, qui trouve le compte disparu : au plus une passe de rattrapage.
	clean := func() error {
		left, err := pg.SQL(`SELECT concat_ws(' ', (SELECT count(*) FROM users WHERE id IN (` + users(members) + `)),
			(SELECT count(*) FROM player_state WHERE user_id IN (` + users(members) + `)), (SELECT count(*) FROM encounters WHERE user_id IN (` + users(members) + `)),
			(SELECT count(*) FROM plausibility_flags WHERE user_id IN (` + users(members) + `)), (SELECT count(*) FROM derived_pending WHERE user_id IN (` + users(members) + `)),
			(SELECT count(*) FROM storage WHERE user_id IN (` + users(members) + `)), (SELECT count(*) FROM leaderboard_record WHERE owner_id IN (` + users(members) + `)))`)
		if err == nil && left != noLeftovers {
			err = fmt.Errorf("lignes restantes %q (comptes, états, rencontres, signalements, projections, stockage, classements)", left)
		}
		return err
	}
	if err := WaitFor(40*time.Second, clean); err != nil {
		t.Error(err)
	}
}

// B1. Un compte recréé avec le même identifiant d'appareil après sa suppression est un
// compte neuf : autre identifiant, profil de départ, aucune rencontre, pas de classement.
func TestAccountRecreatedAfterDeletionIsNewEndToEnd(t *testing.T) {
	members := crowd(t, "retour", 1)
	old := members[0]
	playAll(t, members, "")
	if profile := call(t, old.session, "rpc_get_profile", ""); profile["xp"] != float64(old.total) || old.total == 0 {
		t.Fatalf("profil avant la suppression : %v, attendu %d points", profile, old.total)
	}
	if err := nakama.DeleteAccount(old.session); err != nil {
		t.Fatal(err)
	}
	again, err := nakama.Authenticate(old.device)
	if err != nil || again.UserID == old.session.UserID {
		t.Fatalf("recréation avec le même appareil : %v, identifiant %s (ancien %s)", err, again.UserID, old.session.UserID)
	}
	profile := call(t, again, "rpc_get_profile", "")
	if profile["xp"] != float64(0) || profile["level"] != float64(1) || profile["total_kills"] != float64(0) || profile["best_streak"] != float64(0) ||
		profile["excluded_from_leaderboards"] != false || fmt.Sprint(profile["unlocked_weapons"]) != "[PISTOL]" {
		t.Errorf("profil du compte recréé : %v", profile)
	}
	export := call(t, again, "rpc_export_data", "")
	if fmt.Sprint(export["encounters"]) != "[]" || fmt.Sprint(export["plausibility_flags"]) != "[]" {
		t.Errorf("export du compte recréé : %v", export)
	}
	for _, kind := range []string{"WEEKLY", "BEST_STREAK"} {
		if board := call(t, again, "rpc_get_leaderboard", `{"kind":"`+kind+`"}`); board["own"] != nil || strings.Contains(fmt.Sprint(board["entries"]), old.session.UserID) {
			t.Errorf("classement %s après la recréation : %v", kind, board)
		}
	}
	// Sa première rencontre est celle d'un débutant : vague 1.
	if first := request(t, again, ""); first.out["wave"] != float64(1) {
		t.Errorf("première rencontre du compte recréé : %v", first.out)
	}
	if left := leftovers(t, "'"+old.session.UserID+"'"); left != noLeftovers {
		t.Errorf("ancien compte : %q", left)
	}
	if left := leftovers(t, "'"+again.UserID+"'"); left != "1 1 1 0 0 1 0" {
		t.Errorf("nouveau compte : %q, attendu un compte, un état, une rencontre, un profil", left)
	}
}

// B1 (d). Comptes supprimés hors de l'API client, sans projection en attente : rien ne
// prévient le module. La tâche de nettoyage des joueurs sans compte, lancée au démarrage
// puis toutes les dix minutes, efface leurs données ; les comptes vivants ne sont pas touchés.
func TestAccountsDeletedOutsideTheClientAPIAreCleanedUpEndToEnd(t *testing.T) {
	members := crowd(t, "console", 4)
	playAll(t, members, "")
	gone, alive := members[:3], members[3:]
	sqlExec(t, `DELETE FROM leaderboard_record WHERE owner_id IN (`+users(gone)+`); DELETE FROM users WHERE id IN (`+users(gone)+`)`)
	if left := leftovers(t, users(gone)); left != "0 3 9 3 0 0 0" {
		t.Fatalf("après la suppression hors module : %q, attendu 3 états, 9 rencontres et 3 signalements orphelins", left)
	}
	if err := nakama.Kill(); err != nil {
		t.Fatal(err)
	}
	if err := nakama.Restart(); err != nil {
		t.Fatal(err)
	}
	clean := func() error {
		left, err := pg.SQL(`SELECT (SELECT count(*) FROM player_state WHERE user_id IN (` + users(gone) + `)) + (SELECT count(*) FROM encounters WHERE user_id IN (` + users(gone) + `))
			+ (SELECT count(*) FROM plausibility_flags WHERE user_id IN (` + users(gone) + `))`)
		if err == nil && left != "0" {
			err = fmt.Errorf("%s ligne(s) orpheline(s) restantes", left)
		}
		return err
	}
	if err := WaitFor(30*time.Second, clean); err != nil {
		t.Fatal(err)
	}
	if left := leftovers(t, users(gone)); left != noLeftovers {
		t.Errorf("comptes supprimés hors module, après le nettoyage : %q", left)
	}
	if left := leftovers(t, users(alive)); left != "1 1 3 1 0 1 2" {
		t.Errorf("compte vivant après le nettoyage : %q", left)
	}
	if !strings.Contains(nakama.Logs(), "nettoyage des joueurs sans compte : ") {
		t.Error("nettoyage absent du journal de Nakama")
	}
}
