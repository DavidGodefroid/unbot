package encounter

import (
	"context"
	"errors"
	"slices"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

const (
	shooter  = "11111111-1111-4111-8111-111111111111"
	teammate = "22222222-2222-4222-8222-222222222222"
)

func squadWave(destroyed bool, players ...SquadPlayer) SquadWave {
	return SquadWave{
		MatchID: "5b1d6a52-0000-4000-8000-000000000000.unbot", Wave: 1, Seed: 42, Cell: sampleCell,
		Composition: Composition{Robots: []spawn.Robot{{RobotID: 1, Type: "SOLDIER"}, {RobotID: 2, Type: "MARKSMAN"}}, Pickups: []spawn.Pickup{}},
		StartedAt:   fixtureStart, EndedAt: fixtureStart.Add(40 * time.Second), Destroyed: destroyed, Players: players,
	}
}

// Points au tireur multipliés par sa série, 30 % de ces points aux autres (section 2),
// crédités dans la même transaction que le solo, une ligne de encounters par joueur.
func TestSettleSquadCreditsKillsAndAssists(t *testing.T) {
	f := newFixture(t)
	wave := squadWave(true,
		SquadPlayer{UserID: shooter, Events: []SquadEvent{{Kind: SquadKill, RobotType: "SOLDIER"}, {Kind: SquadKill, RobotType: "MARKSMAN"}}},
		SquadPlayer{UserID: teammate, Events: []SquadEvent{{Kind: SquadAssist, ShooterPoints: 25}, {Kind: SquadAssist, ShooterPoints: 110}, {Kind: SquadLoan, Weapon: "SNIPER_RIFLE"}}},
	)
	if err := f.SettleSquad(context.Background(), wave); err != nil {
		t.Fatal(err)
	}
	s, m := f.state(shooter), f.state(teammate)
	// 25 × 1,0 + 100 × 1,1 = 135 ; assistance 8 + 33 = 41, sans monter le multiplicateur.
	if s.XP != 135 || s.Streak.Score != 135 || s.Streak.Kills != 2 || s.Streak.Groups != 1 || s.TotalKills != 2 || s.BestStreak != 135 {
		t.Errorf("tireur = %+v", s)
	}
	if m.XP != 41 || m.Streak.Score != 41 || m.Streak.Kills != 0 || m.Streak.Groups != 1 || !slices.Equal(m.LoanedWeapons, []string{"SNIPER_RIFLE"}) {
		t.Errorf("coéquipier = %+v", m)
	}
	record := f.store.records[SquadEncounterID(wave.MatchID, 1, teammate)]
	if record == nil || record.Status != StatusCompleted || record.MatchID != wave.MatchID || decodeOutcome(record.Result).Output.Points != 41 {
		t.Fatalf("ligne du coéquipier = %+v", record)
	}
	if f.store.kills[sampleCell] != 2 || f.boards.weekly[shooter] != 135 || f.boards.weekly[teammate] != 41 {
		t.Errorf("kills de la cellule %d, classement %v", f.store.kills[sampleCell], f.boards.weekly)
	}
	// Rejeu : rien n'est crédité deux fois.
	if err := f.SettleSquad(context.Background(), wave); err != nil || f.state(shooter).XP != 135 || f.store.kills[sampleCell] != 2 {
		t.Errorf("rejeu : %v, %+v", err, f.state(shooter))
	}
}

func TestSettleSquadDeathEndsTheStreak(t *testing.T) {
	f := newFixture(t)
	first := squadWave(true, SquadPlayer{UserID: shooter, Events: []SquadEvent{{Kind: SquadKill, RobotType: "SOLDIER"}}})
	if err := f.SettleSquad(context.Background(), first); err != nil {
		t.Fatal(err)
	}
	second := squadWave(false, SquadPlayer{UserID: shooter, Events: []SquadEvent{
		{Kind: SquadLoan, Weapon: "SNIPER_RIFLE"}, {Kind: SquadKill, RobotType: "SOLDIER"}, {Kind: SquadDied}, {Kind: SquadAssist, ShooterPoints: 10},
	}})
	second.Wave = 2
	if err := f.SettleSquad(context.Background(), second); err != nil {
		t.Fatal(err)
	}
	// Avant la mort : 25 + 28 = 53 gardés en record ; après : une série neuve de 3 points.
	got := f.state(shooter)
	if got.BestStreak != 53 || got.Streak.Score != 3 || got.Streak.Kills != 0 || got.Streak.Groups != 0 || got.LoanedWeapons != nil || got.XP != 25+28+3 {
		t.Errorf("après la mort : %+v", got)
	}
	if out := decodeOutcome(f.store.records[SquadEncounterID(second.MatchID, 2, shooter)].Result).Output; out.Points != 31 || out.StreakScore != 3 {
		t.Errorf("sortie = %+v", out)
	}
	alone := squadWave(false, SquadPlayer{UserID: teammate, Events: []SquadEvent{{Kind: SquadKill, RobotType: "SCOUT"}, {Kind: SquadDied}}})
	if err := f.SettleSquad(context.Background(), alone); err != nil {
		t.Fatal(err)
	}
	if out := decodeOutcome(f.store.records[SquadEncounterID(alone.MatchID, 1, teammate)].Result).Output; out.StreakScore != 10 || out.Multiplier != 1 {
		t.Errorf("mort sans point après : la sortie rend le score atteint, %+v", out)
	}
}

func TestSettleSquadSkipsDeletedAccountsAndReportsFailures(t *testing.T) {
	f := newFixture(t)
	f.store.gone[shooter] = true
	f.store.fail["InsertSquad"] = errors.New("panne")
	wave := squadWave(true,
		SquadPlayer{UserID: shooter, Events: []SquadEvent{{Kind: SquadKill, RobotType: "SOLDIER"}}},
		SquadPlayer{UserID: teammate, Events: []SquadEvent{{Kind: SquadAssist, ShooterPoints: 25}}},
	)
	if err := f.SettleSquad(context.Background(), wave); err == nil || f.state(teammate).XP != 0 {
		t.Fatalf("panne : %v, %+v", err, f.state(teammate))
	}
	delete(f.store.fail, "InsertSquad")
	if err := f.SettleSquad(context.Background(), wave); err != nil || f.state(teammate).XP != 8 {
		t.Fatalf("reprise : %v, %+v", err, f.state(teammate))
	}
	if _, found := f.store.players[shooter]; found || f.store.records[SquadEncounterID(wave.MatchID, 1, shooter)] != nil {
		t.Error("compte supprimé : rien ne doit être écrit")
	}
	if a, b := SquadEncounterID("m", 1, "u"), SquadEncounterID("m", 2, "u"); a == b || !uuidPattern.MatchString(a) {
		t.Errorf("identifiants %s, %s", a, b)
	}
}
