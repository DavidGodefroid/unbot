//go:build integration

package itest

import (
	"fmt"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/uber/h3-go/v4"
)

// Course sur 200 comptes : chacun lance sa complétion et deux demandes de rencontre, et
// supprime son compte au même moment (décalé de 0 à 4 ms). Quel que soit l'ordre, aucune
// panne, aucune donnée ne reste une fois les projections en vol terminées, et PostgreSQL
// ne signale aucun interblocage entre les transactions du module (le compte pris en
// premier), celle de la suppression de Nakama et le nettoyage qui la suit.
func TestDeletionRacingRequestsAndCompletionsEndToEnd(t *testing.T) {
	members := crowd(t, "course-200", 200)
	each(members, 16, func(_ int, m *member) { rpcBody(m.session, "rpc_get_profile", "") })
	// Une cellule à elle (anneau 2 de l'exemple) : les kills crédités ici ne se mêlent pas
	// à ceux que comptent les autres tests (encounterCell).
	ring, err := h3.CellFromString(sampleCell).GridDisk(2)
	if err != nil || len(ring) != 19 {
		t.Fatalf("GridDisk : %v, %v", ring, err)
	}
	askAll(t, members, ring[len(ring)-1].String())
	pgLogged, nakamaLogged := len(pg.Logs()), len(nakama.Logs())
	var mu sync.Mutex
	outcomes := map[string]int{}
	note := func(id, v, body string) {
		mu.Lock()
		defer mu.Unlock()
		outcomes[id+" "+v]++
		if v == "panne" || v == "erreur" || strings.HasPrefix(v, "statut") {
			t.Errorf("%s pendant la suppression du compte : %s, %s", id, v, body)
		}
	}
	each(members, 20, func(i int, m *member) {
		var wg sync.WaitGroup
		wg.Go(func() {
			v, body := verdict(m.session, "rpc_complete_encounter", m.payload)
			note("complétion", v, body)
		})
		for range 2 {
			wg.Go(func() {
				v, body := verdict(m.session, "rpc_request_encounter", smallRoom)
				note("demande", v, body)
			})
		}
		time.Sleep(time.Duration(i%10) * 400 * time.Microsecond)
		if err := nakama.DeleteAccount(m.session); err != nil {
			t.Errorf("compte n° %d : %v", i, err)
		}
		wg.Wait()
	})
	t.Logf("réponses pendant la suppression : %v", outcomes)
	// Une projection en vol au moment de la suppression peut réinscrire une ligne de
	// classement ; elle relit le compte, le trouve disparu et l'efface.
	ids := users(members)
	clean := func() error {
		left, err := pg.SQL(`SELECT concat_ws(' ',
			(SELECT count(*) FROM users WHERE id IN (` + ids + `)), (SELECT count(*) FROM player_state WHERE user_id IN (` + ids + `)),
			(SELECT count(*) FROM encounters WHERE user_id IN (` + ids + `)), (SELECT count(*) FROM plausibility_flags WHERE user_id IN (` + ids + `)),
			(SELECT count(*) FROM derived_pending WHERE user_id IN (` + ids + `)), (SELECT count(*) FROM storage WHERE user_id IN (` + ids + `)),
			(SELECT count(*) FROM leaderboard_record WHERE owner_id IN (` + ids + `)))`)
		if err == nil && left != noLeftovers {
			err = fmt.Errorf("lignes restantes %q (comptes, états, rencontres, signalements, projections, stockage, classements)", left)
		}
		return err
	}
	if err := WaitFor(40*time.Second, clean); err != nil {
		t.Error(err)
	}
	for name, logs := range map[string]string{"PostgreSQL": pg.Logs()[pgLogged:], "Nakama": nakama.Logs()[nakamaLogged:]} {
		for _, sign := range []string{"deadlock detected", "40P01", "panne interne", "données de jeu à reprendre"} {
			if strings.Contains(logs, sign) {
				t.Errorf("journal de %s : %q pendant la course", name, sign)
			}
		}
	}
}
