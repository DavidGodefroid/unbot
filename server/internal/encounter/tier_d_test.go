package encounter

import (
	"context"
	"encoding/json"
	"strings"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// issueTier pose, comme issue, une rencontre délivrée au niveau d'appareil tier.
func (f *fixture) issueTier(userID, tier string) string {
	id := f.issue(userID)
	f.store.records[id].DeviceTier = tier
	return id
}

// ADR 0016 : « D » est accepté et gardé avec la rencontre ; une redélivrance garde le
// niveau d'origine, quelle que soit l'entrée.
func TestRequestEncounterKeepsTheDeviceTier(t *testing.T) {
	f := newFixture(t)
	out, err := f.call(t, f.HandleRequestEncounter, player, `{"playable_area_m2":60,"device_tier":"D"}`)
	if err != nil || code(out) != "" {
		t.Fatalf("niveau D : %v, %v", out, err)
	}
	id := out["encounter_id"].(string)
	if tier := f.store.records[id].DeviceTier; tier != "D" {
		t.Errorf("niveau gardé : %q, attendu D", tier)
	}
	again, _ := f.call(t, f.HandleRequestEncounter, player, `{"playable_area_m2":60,"device_tier":"A"}`)
	if again["encounter_id"] != id || f.store.records[id].DeviceTier != "D" {
		t.Errorf("redélivrance : %v, niveau %q", again, f.store.records[id].DeviceTier)
	}
	other, _ := f.call(t, f.HandleRequestEncounter, otherUser, `{"playable_area_m2":60,"device_tier":"B"}`)
	if tier := f.store.records[other["encounter_id"].(string)].DeviceTier; tier != "B" {
		t.Errorf("niveau B gardé : %q", tier)
	}
}

// Une rencontre D crédite l'expérience et la série comme une rencontre A, mais n'entre
// dans aucun classement ; la série qui la contient non plus, même après des rencontres A.
// Une nouvelle série, après la mort, y entre de nouveau.
func TestTierDCreditsProgressButNoLeaderboard(t *testing.T) {
	f, ref := newFixture(t), newFixture(t)
	first := f.complete(t, player, summaryJSON(f.issueTier(player, "A"), ""))
	ref.complete(t, player, summaryJSON(ref.issueTier(player, "A"), ""))
	if f.boards.weekly[player] != 38 || f.boards.best[player] != 38 || first["points"] != json.Number("38") {
		t.Fatalf("rencontre A : %v, classements %v / %v", first, f.boards.weekly, f.boards.best)
	}
	// Même rencontre en D et en A : même sortie, même progression, sauf les classements.
	d := f.complete(t, player, summaryJSON(f.issueTier(player, "D"), ""))
	a := ref.complete(t, player, summaryJSON(ref.issueTier(player, "A"), ""))
	got, want := f.state(player), ref.state(player)
	if show(d) != show(a) || got.XP != want.XP || got.Streak != want.Streak || got.TotalKills != want.TotalKills {
		t.Errorf("sortie D %v, A %v ; état D %+v, A %+v", d, a, got, want)
	}
	if f.boards.weekly[player] != 38 || f.boards.best[player] != 0 || ref.boards.best[player] != want.BestStreak {
		t.Errorf("après D : semaine %d (attendu 38), meilleure série %d (attendu absente)", f.boards.weekly[player], f.boards.best[player])
	}
	// Rencontre A dans la même série : la semaine la compte, la meilleure série reste vide.
	f.complete(t, player, summaryJSON(f.issueTier(player, "A"), ""))
	state := f.state(player)
	if f.boards.weekly[player] <= 38 || f.boards.best[player] != 0 || state.BestStreak != 0 || !state.StreakUnranked ||
		f.mirror.objects[player].BestStreak != 0 {
		t.Errorf("A après D : semaine %d, meilleure série %d, état %+v", f.boards.weekly[player], f.boards.best[player], state)
	}
	// Mort : la série D se termine sans record ; la série suivante, en A, est classée.
	f.complete(t, player, summaryJSON(f.issueTier(player, "A"), `,"died":true`))
	if state := f.state(player); state.BestStreak != 0 || state.StreakUnranked {
		t.Errorf("après la mort : %+v", state)
	}
	f.complete(t, player, summaryJSON(f.issueTier(player, "A"), ""))
	if f.boards.best[player] != 38 || f.state(player).BestStreak != 38 {
		t.Errorf("nouvelle série A : meilleure série %d, état %+v", f.boards.best[player], f.state(player))
	}
}

// Le record d'une série terminée reste quand la série suivante contient une rencontre D.
func TestTierDKeepsTheRecordOfEndedStreaks(t *testing.T) {
	f := newFixture(t)
	f.complete(t, player, summaryJSON(f.issueTier(player, "A"), `,"died":true`))
	f.complete(t, player, summaryJSON(f.issueTier(player, "D"), ""))
	f.complete(t, player, summaryJSON(f.issueTier(player, "D"), ""))
	if state := f.state(player); state.BestStreak != 38 || f.boards.best[player] != 38 || state.Streak.Score <= 38 {
		t.Errorf("record %d, classement %d, série D %d", state.BestStreak, f.boards.best[player], state.Streak.Score)
	}
}

// Vraisemblance identique : un résumé invraisemblable de niveau D est rejeté pareil.
func TestTierDPlausibilityIsUnchanged(t *testing.T) {
	f := newFixture(t)
	id := f.issueTier(player, "D")
	out := f.complete(t, player, strings.Replace(summaryJSON(id, ""), `"duration_ms":1167`, `"duration_ms":100`, 1))
	if code(out) != "IMPLAUSIBLE" || f.store.records[id].Status != StatusRejected || len(f.store.flags) != 1 {
		t.Errorf("résumé trop court en D : %v, état %s, %d signalement(s)", out, f.store.records[id].Status, len(f.store.flags))
	}
}

// Le niveau de la rencontre et l'état « hors classement » de la série figurent dans
// l'export : ce sont des données que le serveur garde sur le joueur (ADR 0013).
func TestExportShowsTheDeviceTier(t *testing.T) {
	f := exporting(t)
	f.complete(t, player, summaryJSON(f.issueTier(player, "A"), `,"died":true`))
	f.complete(t, player, summaryJSON(f.issueTier(player, "D"), ""))
	f.issue(player) // rencontre d'avant la migration 0005 : niveau nul
	body, err := rpc.Call(context.Background(), f.HandleExportData, player, "")
	if err != nil {
		t.Fatal(err)
	}
	for _, want := range []string{`"device_tier":"A"`, `"device_tier":"D"`, `"streak":{"kills":2,"score":38,"groups":1,"loaned_weapons":[],"unranked":true}`} {
		if !strings.Contains(body, want) {
			t.Errorf("export sans %s : %s", want, body)
		}
	}
	if strings.Count(body, `"device_tier"`) != 2 {
		t.Errorf("niveau nul exporté : %s", body)
	}
}

// Un groupe d'escouade (niveaux A à C) dans une série qui contient une rencontre D ne la
// fait pas entrer dans le classement ; la mort la termine et la suivante y entre.
func TestSquadInAnUnrankedStreak(t *testing.T) {
	f := newFixture(t)
	f.store.players[shooter] = &profile.State{UserID: shooter, BestStreak: 20, StreakUnranked: true, Streak: score.Streak{Kills: 1, Score: 30}}
	kill := SquadEvent{Kind: SquadKill, RobotType: "SOLDIER"}
	wave := squadWave(true, SquadPlayer{UserID: shooter, Events: []SquadEvent{kill, {Kind: SquadDied}, kill}})
	if err := f.SettleSquad(context.Background(), wave); err != nil {
		t.Fatal(err)
	}
	// 25 × 1,1 = 28 dans la série D (58), puis mort ; 25 dans la nouvelle série, classée.
	if state := f.state(shooter); state.BestStreak != 25 || state.StreakUnranked || f.boards.best[shooter] != 25 {
		t.Errorf("état %+v, classement %d ; attendu un record de 25", state, f.boards.best[shooter])
	}
}
