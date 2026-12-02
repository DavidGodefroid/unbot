package encounter

import (
	"reflect"
	"strings"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/score"
)

const (
	streakEndedRoom = `{"cell":"` + sampleCell + `","playable_area_m2":12,"device_tier":"A","streak_ended":true}`
	streakKeptRoom  = `{"cell":"` + sampleCell + `","playable_area_m2":12,"device_tier":"A","streak_ended":false}`
)

// inStreak pose un joueur en pleine série : 6 robots, 120 points, 2 groupes, une arme prêtée.
func inStreak(f *fixture) profile.State {
	state := profile.State{UserID: player, XP: 300, BestStreak: 150, TotalKills: 40, Streak: score.Streak{Kills: 6, Score: 120, Groups: 2}, LoanedWeapons: []string{"SNIPER_RIFLE"}}
	f.store.players[player] = cloneState(&state)
	return state
}

// ADR 0006. Le client déclare une mort hors connexion : la série se termine dans la
// transaction de la demande, avant la composition. La rencontre repart en vague 1, le
// résumé suivant est compté au multiplicateur 1, le record et l'expérience restent.
func TestStreakEndedEndsTheStreakBeforeComposing(t *testing.T) {
	f := newFixture(t)
	before := inStreak(f)
	out, err := f.call(t, f.HandleRequestEncounter, player, streakEndedRoom)
	if err != nil || code(out) != "" || show(out["wave"]) != "1" {
		t.Fatalf("demande avec streak_ended : %v, %v ; attendu la vague 1", out, err)
	}
	state := f.state(player)
	want := before
	want.Streak, want.LoanedWeapons = score.Streak{}, nil
	if !reflect.DeepEqual(state, want) {
		t.Fatalf("état après la demande : %+v\nattendu %+v (série et prêt finis, record et expérience gardés)", state, want)
	}
	// La copie du profil suit ; les classements n'ont pas à bouger.
	if !reflect.DeepEqual(f.mirror.objects[player], want) || len(f.store.pending) != 0 || f.boards.writes != 0 {
		t.Errorf("projections : copie %+v, file %v, %d écriture(s) de classement", f.mirror.objects[player], f.store.pending, f.boards.writes)
	}
	// Le groupe est celui d'un début de série : même budget qu'un joueur sans série.
	id := out["encounter_id"].(string)
	if f.store.records[id].Wave != 1 {
		t.Errorf("rencontre enregistrée : %+v", f.store.records[id])
	}
	// Résumé suivant : premier robot au multiplicateur 1, et l'arme prêtée n'est plus admise.
	done := f.complete(t, player, f.fight(id))
	robots := f.store.records[id].Composition.Robots
	first := int64(f.Balance.Robots.Robots[robots[0].Type].Points)
	total := int64(0)
	for i, robot := range robots {
		total += (int64(f.Balance.Robots.Robots[robot.Type].Points)*int64(10+i) + 5) / 10
	}
	if code(done) != "" || show(done["points"]) != show(total) || show(done["streak_score"]) != show(total) || total < first {
		t.Errorf("résumé après la fin de série : %v ; attendu %d points comptés depuis le multiplicateur 1", done, total)
	}
	if after := f.state(player); after.BestStreak != 150 || after.Streak.Kills != len(robots) || after.XP != 300+total {
		t.Errorf("état après le résumé : %+v", after)
	}
}

// ADR 0007. Une rencontre X est en cours (délivrée en vague 3, pas complétée) quand le
// client déclare une mort hors connexion : X est redélivrée à l'identique, la série se
// termine dans la transaction de la demande, et X est créditée dans la nouvelle série,
// depuis le multiplicateur 1. Après X : la série vaut les seuls robots et points de X, un
// groupe, et la demande suivante est en vague 2. best_streak reste l'ancien record :
// l'ancienne série (120 points) n'y ajoute rien. Renvoyer le champ ensuite ne change rien.
func TestStreakEndedEndsTheStreakOnARedelivery(t *testing.T) {
	f := newFixture(t)
	before := inStreak(f)
	first, err := f.call(t, f.HandleRequestEncounter, player, smallRoom)
	if err != nil || show(first["wave"]) != "3" {
		t.Fatalf("première demande : %v, %v", first, err)
	}
	id := first["encounter_id"].(string)
	stored := *f.store.records[id]
	again, err := f.call(t, f.HandleRequestEncounter, player, streakEndedRoom)
	want := before
	want.Streak, want.LoanedWeapons = score.Streak{}, nil
	if err != nil || !reflect.DeepEqual(again, first) || !reflect.DeepEqual(*f.store.records[id], stored) || !reflect.DeepEqual(f.state(player), want) {
		t.Fatalf("redélivrance avec streak_ended : %v, %v, état %+v ; attendu la même rencontre et la série à zéro (%+v)", again, err, f.state(player), want)
	}
	// La copie du profil suit la fin de série ; les classements n'ont pas à bouger.
	if !reflect.DeepEqual(f.mirror.objects[player], want) || len(f.store.pending) != 0 || f.boards.writes != 0 {
		t.Errorf("projections : copie %+v, file %v, %d écriture(s) de classement", f.mirror.objects[player], f.store.pending, f.boards.writes)
	}
	// Réponse perdue : le client renvoie le champ, X est redélivrée, rien ne bouge plus.
	if third, err := f.call(t, f.HandleRequestEncounter, player, streakEndedRoom); err != nil || !reflect.DeepEqual(third, first) || !reflect.DeepEqual(f.state(player), want) {
		t.Fatalf("second envoi du champ : %v, %v, état %+v", third, err, f.state(player))
	}
	// X est créditée dans la nouvelle série : multiplicateur 1 au premier robot.
	done := f.complete(t, player, f.fight(id))
	robots := stored.Composition.Robots
	points, oldStreak := int64(0), int64(0)
	for i, robot := range robots {
		value := int64(f.Balance.Robots.Robots[robot.Type].Points)
		points += (value*int64(10+i) + 5) / 10
		oldStreak += (value*int64(10+before.Streak.Kills+i) + 5) / 10
	}
	if code(done) != "" || show(done["points"]) != show(points) || show(done["streak_score"]) != show(points) {
		t.Fatalf("complétion de X : %v ; attendu %d points comptés depuis le multiplicateur 1", done, points)
	}
	after := f.state(player)
	wantAfter := profile.State{
		UserID: player, XP: before.XP + points, BestStreak: max(before.BestStreak, points), TotalKills: before.TotalKills + int64(len(robots)),
		Streak: score.Streak{Kills: len(robots), Score: points, Groups: 1},
	}
	if !reflect.DeepEqual(after, wantAfter) {
		t.Errorf("état après X : %+v\nattendu %+v", after, wantAfter)
	}
	// Sans la fin de série, best_streak aurait pris l'ancienne série plus X.
	if inflated := before.Streak.Score + oldStreak; inflated <= before.BestStreak || after.BestStreak >= inflated {
		t.Errorf("best_streak %d : le cas ne montre rien (ancienne série + X = %d, record %d)", after.BestStreak, inflated, before.BestStreak)
	}
	if next, err := f.call(t, f.HandleRequestEncounter, player, smallRoom); err != nil || show(next["wave"]) != "2" {
		t.Errorf("demande suivante sans le champ : %v, %v ; attendu la vague 2", next, err)
	}
}

// Sans le champ (ou à faux), une redélivrance ne touche pas à la série.
func TestRedeliveryWithoutStreakEndedKeepsTheStreak(t *testing.T) {
	for _, payload := range []string{smallRoom, streakKeptRoom} {
		f := newFixture(t)
		before := inStreak(f)
		first, err := f.call(t, f.HandleRequestEncounter, player, smallRoom)
		if err != nil {
			t.Fatal(err)
		}
		again, err := f.call(t, f.HandleRequestEncounter, player, payload)
		if err != nil || !reflect.DeepEqual(again, first) || !reflect.DeepEqual(f.state(player), before) || len(f.mirror.objects) != 0 {
			t.Errorf("redélivrance (%s) : %v, %v, état %+v ; attendu la série intacte", payload, again, err, f.state(player))
		}
		id := first["encounter_id"].(string)
		if done := f.complete(t, player, f.fight(id)); code(done) != "" || f.state(player).Streak.Groups != 3 {
			t.Errorf("complétion dans la série : %v, état %+v", done, f.state(player))
		}
	}
}

// Champ absent ou faux : rien ne change. Valeur non booléenne : INVALID_ARGUMENT, sans
// rien écrire. Joueur sans série : rien à terminer, rien à projeter.
func TestStreakEndedAbsentFalseOrMalformed(t *testing.T) {
	for name, payload := range map[string]string{"absent": smallRoom, "faux": streakKeptRoom} {
		f := newFixture(t)
		before := inStreak(f)
		out, err := f.call(t, f.HandleRequestEncounter, player, payload)
		if err != nil || show(out["wave"]) != "3" || !reflect.DeepEqual(f.state(player), before) || len(f.mirror.objects) != 0 {
			t.Errorf("champ %s : %v, %v, état %+v ; attendu la vague 3 et la série intacte", name, out, err, f.state(player))
		}
	}
	for _, value := range []string{`"true"`, `1`, `0`, `null`, `"oui"`, `[true]`, `{}`} {
		f := newFixture(t)
		before := inStreak(f)
		out, err := f.call(t, f.HandleRequestEncounter, player, strings.Replace(streakEndedRoom, `"streak_ended":true`, `"streak_ended":`+value, 1))
		if err != nil || code(out) != "INVALID_ARGUMENT" || len(f.store.records) != 0 || !reflect.DeepEqual(f.state(player), before) || f.store.commits != 0 {
			t.Errorf("streak_ended = %s : %v, %v ; attendu INVALID_ARGUMENT sans rien écrire", value, out, err)
		}
	}
	// Sans série en cours : la demande est celle d'un joueur neuf, une seule projection (la création).
	f := newFixture(t)
	out, err := f.call(t, f.HandleRequestEncounter, player, streakEndedRoom)
	if err != nil || show(out["wave"]) != "1" || f.state(player).Streak != (score.Streak{}) {
		t.Errorf("joueur sans série : %v, %v", out, err)
	}
	// Panne à l'écriture de la fin de série : rien n'est validé, la série est intacte.
	g := newFixture(t)
	before := inStreak(g)
	g.store.fail["SavePlayer"] = errBoom
	if _, err := g.call(t, g.HandleRequestEncounter, player, streakEndedRoom); err == nil || !reflect.DeepEqual(g.state(player), before) || len(g.store.records) != 0 {
		t.Errorf("panne à la fin de série : %v, état %+v", err, g.state(player))
	}
}
