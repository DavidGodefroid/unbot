//go:build integration

package itest

import (
	"encoding/json"
	"fmt"
	"net/http"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/uber/h3-go/v4"

	"github.com/davidgodefroid/unbot/server/internal/threat"
)

const period = 30 * time.Minute // threat.period_minutes de balance/spawn.json

// Rencontre posée par TestMain, terminée il y a 25 h (issue #275).
const (
	joinUser      = "00000000-0000-4000-8000-0000000000b1"
	joinEncounter = "00000000-0000-4000-8000-0000000000b2"
)

// Issue #275 : une fois la cellule effacée par la rétention lancée au chargement du
// module, aucune jointure avec cell_state ne la retrouve, ni par cell_kills_applied ni par
// les kills du résultat dans la période de complétion. L'autre cellule de la période garde
// ses kills : seule la cellule effacée perd les siens.
func TestClearedCellCannotBeJoinedEndToEnd(t *testing.T) {
	cleared := func() error {
		row, err := pg.SQL(`SELECT cell IS NULL, cell_kills_applied IS NULL, composition = '{}'::jsonb FROM encounters WHERE id = '` + joinEncounter + `'`)
		if err == nil && row != "t|t|t" {
			err = fmt.Errorf("rencontre de plus de 24 h : cellule, kills appliqués, composition effacés ? %q", row)
		}
		return err
	}
	if err := WaitFor(15*time.Second, cleared); err != nil {
		t.Fatal(err)
	}
	found := sqlExec(t, `SELECT c.cell FROM encounters e
		JOIN cell_state c ON c.period_start <= e.completed_at AND e.completed_at < c.period_start + interval '30 minutes'
			AND c.kills_in_period IN (e.cell_kills_applied, (e.result->>'kills')::int)
		WHERE e.id = '`+joinEncounter+`'`)
	if found != "" {
		t.Errorf("la jointure avec cell_state retrouve la cellule effacée : %q", found)
	}
	if kept := sqlExec(t, `SELECT string_agg(cell || '=' || kills_in_period, ',' ORDER BY cell) FROM cell_state WHERE cell LIKE 'jointure-%'`); kept != "jointure-autre=7,jointure-cible=0" {
		t.Errorf("kills de cell_state : %q, attendu jointure-autre=7,jointure-cible=0", kept)
	}
}

// awayFromBoundary attend, si la période se termine dans moins de 5 secondes, qu'elle
// soit passée : les tests qui comparent deux appels ne chevauchent pas deux périodes.
func awayFromBoundary() time.Time {
	end := threat.PeriodStart(time.Now(), period).Add(period)
	if time.Until(end) < 5*time.Second {
		time.Sleep(time.Until(end) + time.Second)
	}
	return threat.PeriodStart(time.Now(), period)
}

func TestEnterCell(t *testing.T) {
	first, second := login(t, "cellule-a"), login(t, "cellule-b")
	start := awayFromBoundary()
	want := map[string]any{
		"api_version": "1.0", "cell": sampleCell,
		"threat_level":   float64(threat.Base(sampleCell, start, 1, 5)),
		"period_ends_at": start.Add(period).Format(time.RFC3339),
	}
	for _, session := range []*Session{first, second, first} { // deux joueurs, même menace
		out := call(t, session, "rpc_enter_cell", `{"cell":"`+sampleCell+`"}`)
		if fmt.Sprint(out) != fmt.Sprint(want) {
			t.Errorf("réponse %v, attendu %v", out, want)
		}
	}
	rows, err := pg.SQL(`SELECT threat_level, kills_in_period, to_char(period_start AT TIME ZONE 'UTC', 'MI:SS') FROM cell_state WHERE cell = '` + sampleCell + `'`)
	wantRow := fmt.Sprintf("%v|0|%s", want["threat_level"], start.Format("04:05"))
	if err != nil || rows != wantRow {
		t.Errorf("cell_state : %q (%v), attendu une ligne %q", rows, err, wantRow)
	}

	parent, _ := h3.CellFromString(sampleCell).Parent(8)
	child, _ := h3.CellFromString(sampleCell).CenterChild(10)
	invalid := []string{"", "891f1d48a37fff", "891F1D48A37FFFF", parent.String(), child.String(), "48.8566,2.3522"}
	payloads := []string{``, `{}`, `{"cell":12}`, `{"CELL":"` + sampleCell + `"}`}
	for _, cell := range invalid {
		payloads = append(payloads, fmt.Sprintf(`{"cell":%q}`, cell))
	}
	for _, payload := range payloads {
		if code := errorCode(call(t, first, "rpc_enter_cell", payload)); code != "INVALID_ARGUMENT" {
			t.Errorf("entrée %s : code %q, attendu INVALID_ARGUMENT", payload, code)
		}
	}
	query := `SELECT count(*) FROM cell_state WHERE cell IN ('` + strings.Join(invalid, `', '`) + `')`
	if count, err := pg.SQL(query); err != nil || count != "0" {
		t.Errorf("%s ligne(s) créée(s) par des entrées invalides (%v)", count, err)
	}
}

func TestEnterCellConcurrentAndBonus(t *testing.T) {
	session := login(t, "bonus")
	start := awayFromBoundary()
	// Kills de la période précédente : 50 ne donne rien, 51 donne +1 (plafonné à 5).
	neighbors, err := h3.CellFromString(sampleCell).GridDisk(1)
	if err != nil || len(neighbors) < 3 {
		t.Fatalf("GridDisk : %v, %v", neighbors, err)
	}
	cells := map[string]int{neighbors[1].String(): 50, neighbors[2].String(): 51}
	for cell, kills := range cells {
		if _, err := pg.SQL(fmt.Sprintf(`INSERT INTO cell_state (cell, period_start, threat_level, kills_in_period)
			VALUES ('%s', to_timestamp(%d), 1, %d)`, cell, start.Add(-period).Unix(), kills)); err != nil {
			t.Fatal(err)
		}
	}
	for cell, kills := range cells {
		want := threat.Base(cell, start, 1, 5)
		if kills > 50 {
			want = min(want+1, 5)
		}
		levels := make([]any, 24)
		var wg sync.WaitGroup
		for i := range levels {
			wg.Go(func() {
				if status, body, err := nakama.RPC(session, "rpc_enter_cell", `{"cell":"`+cell+`"}`); err == nil && status == http.StatusOK {
					var out map[string]any
					_ = json.Unmarshal([]byte(body), &out)
					levels[i] = out["threat_level"]
				}
			})
		}
		wg.Wait()
		for _, level := range levels {
			if level != float64(want) {
				t.Fatalf("%s (%d kills avant) : menaces %v, attendu %d pour les 24 appels simultanés", cell, kills, levels, want)
			}
		}
		if count, err := pg.SQL(fmt.Sprintf(`SELECT count(*) FROM cell_state WHERE cell = '%s' AND period_start = to_timestamp(%d)`, cell, start.Unix())); err != nil || count != "1" {
			t.Errorf("%s : %s ligne(s) pour la période en cours (%v), attendu 1", cell, count, err)
		}
	}
}
