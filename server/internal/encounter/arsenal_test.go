package encounter

import (
	"fmt"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// issueGroup pose une rencontre délivrée au joueur à l'heure courante, avec cette composition.
func (f *fixture) issueGroup(composition Composition) string {
	id, _ := newID(f.Entropy)
	f.store.records[id] = &Record{
		ID: id, UserID: player, Seed: 1, Wave: 1, Status: StatusIssued,
		IssuedAt: f.now, ExpiresAt: f.now.Add(time.Hour), Composition: composition,
	}
	return id
}

func robots(types ...string) []spawn.Robot {
	out := make([]spawn.Robot, len(types))
	for i, robotType := range types {
		out[i] = spawn.Robot{RobotID: i + 1, Type: robotType}
	}
	return out
}

// B2 et B3 : une caisse d'arme prête son arme jusqu'à la mort du joueur. Elle sert au
// groupe suivant, compte pour le minimum de tirs, et disparaît avec la série.
func TestLoanedWeaponLastsUntilTheStreakEnds(t *testing.T) {
	f := newFixture(t)
	f.profiles.profiles[player] = &profile.Stored{XP: 300} // niveau 2 : pistolet seul
	crate := spawn.Pickup{PickupID: 1, Type: "WEAPON_CRATE", Weapon: "SNIPER_RIFLE"}
	brute := `{"encounter_id":"%s","duration_ms":600,"shots_fired":2,"kills":[{"robot_id":1,"weapon":"%s","weak_point":%v,"at_ms":600}],"died":%v}`
	// Sans caisse : une Brute en deux tirs est invraisemblable au pistolet.
	alone := f.issueGroup(Composition{Robots: robots("BRUTE")})
	if out := f.complete(t, player, fmt.Sprintf(brute, alone, "PISTOL", false, false)); code(out) != "IMPLAUSIBLE" || f.store.flags[0].rule != RuleShotsFired {
		t.Fatalf("Brute en deux tirs sans fusil de précision : %v", out)
	}
	// Rencontre de la caisse, gardée par un Soldat : détruit au pistolet. Le serveur ne
	// sait pas si la caisse a été ramassée ; l'arme est admise dès qu'elle est délivrée.
	guarded := f.issueGroup(Composition{Robots: robots("SOLDIER"), Pickups: []spawn.Pickup{crate}})
	soldier := `{"encounter_id":"%s","duration_ms":600,"shots_fired":3,"kills":[{"robot_id":1,"weapon":"PISTOL","at_ms":600}]}`
	if out := f.complete(t, player, fmt.Sprintf(soldier, guarded)); code(out) != "" {
		t.Fatalf("rencontre de la caisse : %v", out)
	}
	if loaned := f.profiles.profiles[player].LoanedWeapons; fmt.Sprint(loaned) != "[SNIPER_RIFLE]" {
		t.Fatalf("armes prêtées après la rencontre de la caisse : %v", loaned)
	}
	// B2, groupe suivant : Brute, shots_fired 2, kill au pistolet (une balle de précision
	// au point faible, 240, puis une de pistolet).
	next := f.issueGroup(Composition{Robots: robots("BRUTE")})
	if out := f.complete(t, player, fmt.Sprintf(brute, next, "PISTOL", false, false)); code(out) != "" {
		t.Errorf("Brute en deux tirs, kill au pistolet, fusil de précision prêté : %v", out)
	}
	// B3, groupe d'après : kill au fusil prêté, puis mort. Le prêt finit avec la série.
	last := f.issueGroup(Composition{Robots: robots("BRUTE")})
	if out := f.complete(t, player, fmt.Sprintf(brute, last, "SNIPER_RIFLE", true, true)); code(out) != "" {
		t.Errorf("kill au fusil prêté deux groupes après la caisse : %v", out)
	}
	if stored := f.profiles.profiles[player]; len(stored.LoanedWeapons) != 0 || stored.Streak.Kills != 0 {
		t.Errorf("après la mort : %+v", stored)
	}
	after := f.issueGroup(Composition{Robots: robots("BRUTE")})
	if out := f.complete(t, player, fmt.Sprintf(brute, after, "SNIPER_RIFLE", true, false)); code(out) != "IMPLAUSIBLE" || f.store.flags[1].rule != RuleWeaponLocked {
		t.Errorf("fusil prêté après la mort : %v, %+v", out, f.store.flags)
	}
}

// Point 6 : les armes disponibles sont recalculées kill par kill, comme
// Progression.AddPoints. À 10 points du niveau 3, l'Éclaireur (10 points) débloque le
// fusil d'assaut, qui peut détruire le Soldat de la même rencontre.
func TestWeaponUnlockedDuringTheEncounter(t *testing.T) {
	summary := `{"encounter_id":"%s","duration_ms":900,"shots_fired":5,"kills":[` +
		`{"robot_id":%d,"weapon":"%s","at_ms":0},{"robot_id":%d,"weapon":"%s","at_ms":900}]}`
	f := newFixture(t)
	f.profiles.profiles[player] = &profile.Stored{XP: 890}
	id := f.issueGroup(Composition{Robots: robots("SCOUT", "SOLDIER")})
	out := f.complete(t, player, fmt.Sprintf(summary, id, 1, "PISTOL", 2, "ASSAULT_RIFLE"))
	if code(out) != "" || show(out["level"], out["unlocked"]) != "3 [ASSAULT_RIFLE]" {
		t.Errorf("Soldat détruit au fusil d'assaut débloqué par l'Éclaireur : %v", out)
	}
	// Dans l'autre ordre, le fusil n'était pas encore débloqué au premier kill.
	f = newFixture(t)
	f.profiles.profiles[player] = &profile.Stored{XP: 890}
	id = f.issueGroup(Composition{Robots: robots("SCOUT", "SOLDIER")})
	out = f.complete(t, player, fmt.Sprintf(summary, id, 2, "ASSAULT_RIFLE", 1, "PISTOL"))
	if code(out) != "IMPLAUSIBLE" || f.store.flags[0].rule != RuleWeaponLocked {
		t.Errorf("fusil d'assaut utilisé avant son déblocage : %v, %+v", out, f.store.flags)
	}
}
