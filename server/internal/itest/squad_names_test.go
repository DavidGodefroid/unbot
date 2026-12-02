//go:build integration

package itest

import (
	"net/http"
	"testing"
)

// ADR 0015 : chaque SquadRoster porte le pseudonyme filtré de chaque membre (ADR 0013), celui
// que rend rpc_get_profile : le pseudonyme choisi, sinon le nom d'utilisateur que Nakama a tiré.
func TestSquadRosterCarriesDisplayNamesEndToEnd(t *testing.T) {
	t.Parallel()
	chosen := map[int]string{0: "  Zoé  la Rouge ", 1: "Bob"}
	_, players := openSquadWith(t, "squad-names", func(i int, s *Session) {
		if name, ok := chosen[i]; ok {
			if status, body, err := nakama.Do(http.MethodPut, "/v2/account", s.bearer, map[string]any{"display_name": name}); err != nil || status != http.StatusOK {
				t.Fatalf("pseudonyme de %d : %d %s %v", i, status, body, err)
			}
		}
	})
	want := map[string]string{}
	for i, p := range players {
		_, name := accountNames(t, p.session)
		want[p.id()] = name
		if i == 0 && name != "Zoé la Rouge" {
			t.Fatalf("pseudonyme enregistré %q", name)
		}
		if name == "" {
			t.Fatalf("compte %d sans pseudonyme", i)
		}
	}
	for _, p := range players {
		await(t, "pseudonymes de l'escouade", func() bool {
			seats := lastRoster(t, p).GetSeats()
			if len(seats) != len(players) {
				return false
			}
			for _, seat := range seats {
				if seat.GetDisplayName() != want[seat.GetUserId()] {
					return false
				}
			}
			return true
		})
	}
	if seats := lastRoster(t, players[3]).GetSeats(); seats[1].GetDisplayName() != "Bob" {
		t.Errorf("siège 2 : %q", seats[1].GetDisplayName())
	}
}
