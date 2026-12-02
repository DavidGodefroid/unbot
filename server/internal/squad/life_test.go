package squad

import (
	"math"
	"slices"
	"testing"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

var far = math.Inf(1)

// run avance de seconds par pas de 1/15 s, coéquipier à distance nearest, et rend les
// événements dans l'ordre.
func run(l *life, seconds, nearest float64) []lifeEvent {
	var events []lifeEvent
	for i := 0; i < int(math.Round(seconds*15)); i++ {
		events = append(events, l.tick(1.0/15, nearest)...)
	}
	return events
}

func TestReviveHeldThreeSecondsUnderTwoMeters(t *testing.T) {
	l := newLife(loadBalance(t).Player)
	if l.damage(99) || !l.damage(1) || l.status != matchpb.PlayerStatus_DOWNED || l.points() != 0 {
		t.Fatalf("100 points de dégâts : %+v", l)
	}
	if l.damage(10) || l.heal(1) {
		t.Error("à terre : ni dégâts ni soin")
	}
	// À 2 m exactement, la relève ne progresse pas ; s'éloigner la remet à zéro.
	if events := run(l, 5, 2.0); len(events) != 0 || l.reviveProgress != 0 {
		t.Fatalf("à 2 m : %v, progression %v", events, l.reviveProgress)
	}
	run(l, 2, 1.9)
	run(l, 1.0/15, far)
	if l.reviveProgress != 0 {
		t.Fatal("la progression doit retomber à zéro quand le coéquipier s'éloigne")
	}
	if events := run(l, 2.9, 1.9); len(events) != 0 {
		t.Fatalf("relevé avant 3 s : %v", events)
	}
	if events := run(l, 0.2, 1.9); !slices.Equal(events, []lifeEvent{eventRevived}) || l.points() != 50 || !l.canPlay() {
		t.Fatalf("relève : %v, vie %d", events, l.points())
	}
}

func TestDownedExpiresThenRecovers(t *testing.T) {
	l := newLife(loadBalance(t).Player)
	l.damage(100)
	if events := run(l, 44.9, far); len(events) != 0 || l.remainingMs() > 200 {
		t.Fatalf("avant 45 s : %v, reste %d ms", events, l.remainingMs())
	}
	if events := run(l, 0.2, far); !slices.Equal(events, []lifeEvent{eventDied}) || l.status != matchpb.PlayerStatus_RECOVERING {
		t.Fatalf("fin du temps à terre : %v", events)
	}
	// En récupération, un coéquipier proche ne relève plus.
	if events := run(l, 59.7, 0.5); len(events) != 0 {
		t.Fatalf("récupération : %v", events)
	}
	if events := run(l, 0.4, far); !slices.Equal(events, []lifeEvent{eventRecovered}) || l.points() != 100 {
		t.Fatalf("fin de la récupération : %v, vie %d", events, l.points())
	}
}

func TestReviveWinsOnTheStepTheTimerExpires(t *testing.T) {
	l := newLife(loadBalance(t).Player)
	l.damage(100)
	run(l, 42, far)
	if events := l.tick(3, 1); !slices.Equal(events, []lifeEvent{eventRevived}) {
		t.Fatalf("relève et expiration au même pas : %v", events)
	}
}

func TestRegenerationAfterDelayUpToCap(t *testing.T) {
	l := newLife(loadBalance(t).Player)
	l.damage(80)
	run(l, 6, far)
	if l.points() != 20 {
		t.Fatalf("à découvert : %d", l.points())
	}
	l.cover = true
	l.damage(1)
	run(l, 4, far)
	if l.points() != 19 {
		t.Fatalf("pendant le délai : %d", l.points())
	}
	l.heal(0.01)
	if l.points() != 20 {
		t.Fatalf("pendant le délai : %d", l.points())
	}
	run(l, 2, far)
	if l.points() != 30 {
		t.Errorf("2 s après le délai : %d, attendu 30", l.points())
	}
	run(l, 10, far)
	if l.points() != 50 {
		t.Errorf("plafond : %d", l.points())
	}
	l.paused = true
	if l.damage(10) || l.shownStatus() != matchpb.PlayerStatus_PAUSED || l.heal(1) {
		t.Error("en pause : ni dégâts ni soin")
	}
	l.paused = false
	if !l.heal(0.25) || l.points() != 75 || !l.heal(1) || l.points() != 100 || l.heal(1) {
		t.Error("trousse : vie pleine, puis plus consommée")
	}
}
