package profile

import (
	"context"
	"errors"
	"strings"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/score"
)

func TestUpdateWritesProgressAndRecomputesLevel(t *testing.T) {
	store := &fakeStore{objects: trusted(`{"xp":890,"level":2,"unlocked_weapons":["PISTOL"],"settings":{"haptics":false}}`)}
	s := newService(store)
	stored, err := s.Update(context.Background(), "u1", func(p *Stored) error {
		p.XP += 10
		p.TotalKills += 2
		p.Streak = score.Streak{Kills: 2, Score: 38, Groups: 1}
		return nil
	})
	if err != nil || stored.Level != 3 || len(stored.UnlockedWeapons) != 2 {
		t.Fatalf("profil = %+v, %v ; attendu le niveau 3 et deux armes", stored, err)
	}
	value := store.objects["u1"].Value
	for _, want := range []string{`"xp":900`, `"level":3`, `"ASSAULT_RIFLE"`, `"total_kills":2`, `"streak":{"kills":2,"score":38,"groups":1}`, `"haptics":false`} {
		if !strings.Contains(value, want) {
			t.Errorf("objet stocké sans %s : %s", want, value)
		}
	}
	// Relu tel quel, sans nouvelle écriture.
	reloaded, err := s.Load(context.Background(), "u1")
	if err != nil || reloaded.Streak != stored.Streak || store.writes != 1 {
		t.Errorf("relecture = %+v, %v, %d écriture(s)", reloaded, err, store.writes)
	}
}

func TestUpdateCreatesTheProfileAndRetriesOnConflict(t *testing.T) {
	// Premier appel du joueur : le profil est créé avec le changement.
	created := &fakeStore{}
	stored, err := newService(created).Update(context.Background(), "u1", func(p *Stored) error {
		p.ExcludedFromLeaderboards = true
		return nil
	})
	if err != nil || !stored.ExcludedFromLeaderboards || stored.Level != 1 || created.writes != 1 {
		t.Errorf("création par Update : %+v, %v", stored, err)
	}
	// Un autre appel écrit entre la lecture et l'écriture : le changement est rejoué sur
	// le profil relu, rien n'est perdu.
	raced := &fakeStore{objects: trusted(`{"xp":100}`), raceValue: `{"xp":500}`}
	calls := 0
	stored, err = newService(raced).Update(context.Background(), "u1", func(p *Stored) error {
		calls++
		p.XP += 10
		return nil
	})
	if err != nil || stored.XP != 510 || calls != 2 || !strings.Contains(raced.objects["u1"].Value, `"xp":510`) {
		t.Errorf("après une écriture concurrente : %+v, %v, %d appel(s)", stored, err, calls)
	}
}

func TestUpdateFailures(t *testing.T) {
	refused := errors.New("refus")
	store := &fakeStore{objects: trusted(`{"xp":100}`)}
	s := newService(store)
	if _, err := s.Update(context.Background(), "u1", func(*Stored) error { return refused }); !errors.Is(err, refused) || store.writes != 0 {
		t.Errorf("erreur du changement : %v, %d écriture(s)", err, store.writes)
	}
	store.writeErr = ErrConflict
	if _, err := s.Update(context.Background(), "u1", func(*Stored) error { return nil }); err == nil || store.writes != updateAttempts {
		t.Errorf("conflits répétés : %v après %d écriture(s)", err, store.writes)
	}
	// Une série négative n'est pas crue : le profil est remplacé.
	bad := &fakeStore{objects: trusted(`{"xp":10,"streak":{"kills":-1}}`)}
	if stored, err := newService(bad).Load(context.Background(), "u1"); err != nil || stored.XP != 0 {
		t.Errorf("série négative acceptée : %+v, %v", stored, err)
	}
}
