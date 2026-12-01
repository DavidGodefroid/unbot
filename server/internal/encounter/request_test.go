package encounter

import (
	"encoding/json"
	"fmt"
	"regexp"
	"strings"
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/score"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

func TestRequestEncounterNominal(t *testing.T) {
	f := newFixture(t)
	// Niveau 5, deux groupes déjà détruits dans la série.
	f.profiles.profiles[player] = &profile.Stored{XP: 3000, Streak: score.Streak{Kills: 7, Score: 200, Groups: 2}}
	out, err := f.call(t, f.HandleRequestEncounter, player, `{"cell":"`+sampleCell+`","playable_area_m2":34.5,"device_tier":"A","inconnu":1}`)
	if err != nil || code(out) != "" {
		t.Fatalf("réponse %v, %v", out, err)
	}
	id, _ := out["encounter_id"].(string)
	if !regexp.MustCompile(`^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$`).MatchString(id) {
		t.Errorf("encounter_id %q n'est pas un UUID version 4", id)
	}
	record := f.store.records[id]
	if record == nil || len(f.store.records) != 1 {
		t.Fatalf("rencontre %q absente du stockage", id)
	}
	seed, seedErr := out["seed"].(json.Number).Int64()
	if seedErr != nil || seed < 0 || uint64(seed) != record.Seed {
		t.Errorf("seed %v (%v) : attendu un entier de 63 bits égal à la graine enregistrée %d", out["seed"], seedErr, record.Seed)
	}
	// Même groupe que la fonction portée de Game.Core, avec la graine délivrée : menace
	// de la cellule, niveau et armes du profil, groupes détruits dans la série.
	want, _ := spawn.Generate(f.Balance, record.Seed, 34.5, 3, 5, 2, 1, []string{"PISTOL", "ASSAULT_RIFLE"})
	wantJSON, _ := json.Marshal(map[string]any{"robots": want.Robots, "pickups": want.Pickups})
	gotJSON, _ := json.Marshal(map[string]any{"robots": out["robots"], "pickups": out["pickups"]})
	if string(gotJSON) != string(wantJSON) || len(want.Robots) < 4 {
		t.Errorf("groupe %s, attendu %s", gotJSON, wantJSON)
	}
	if fmt.Sprintf("%v %v %v %v", out["threat_level"], out["wave"], out["expires_at"], out["api_version"]) != "3 3 2026-12-01T12:00:00Z 1.0" || len(out) != 8 {
		t.Errorf("réponse %v : attendu menace 3, vague 3, expiration une heure après l'émission", out)
	}
	if record.UserID != player || record.Cell != sampleCell || record.Wave != 3 || record.Status != StatusIssued ||
		!record.IssuedAt.Equal(f.now) || record.ExpiresAt.Sub(record.IssuedAt) != time.Hour ||
		len(record.Composition.Robots) != len(want.Robots) {
		t.Errorf("ligne enregistrée %+v", record)
	}
	// Ni surface ni niveau d'appareil dans ce qui est gardé, ni niveau de menace (point 9) :
	// hachage public de (cellule, période), il permettrait de retrouver la cellule effacée.
	stored, _ := json.Marshal(record.Composition)
	if strings.Contains(string(stored), "34.5") || strings.Contains(string(stored), "tier") || strings.Contains(string(stored), "threat") {
		t.Errorf("composition enregistrée : %s", stored)
	}
}

// Localisation refusée : menace par défaut (2), aucune cellule demandée ni enregistrée.
func TestRequestEncounterWithoutCell(t *testing.T) {
	for _, payload := range []string{`{"playable_area_m2":12,"device_tier":"C"}`, `{"cell":"","playable_area_m2":12,"device_tier":"B"}`} {
		f := newFixture(t)
		out, err := f.call(t, f.HandleRequestEncounter, player, payload)
		if err != nil || fmt.Sprintf("%v %v", out["threat_level"], out["wave"]) != "2 1" || len(f.cells.asked) != 0 {
			t.Fatalf("%s : réponse %v, %v, cellules demandées %v", payload, out, err, f.cells.asked)
		}
		for _, record := range f.store.records {
			if record.Cell != "" {
				t.Errorf("%s : ligne enregistrée %+v", payload, record)
			}
		}
		if pickups, ok := out["pickups"].([]any); !ok || len(pickups) != 0 {
			t.Errorf("%s : pickups = %v, attendu un tableau vide au niveau 1", payload, out["pickups"])
		}
	}
}

// Base en panne : panne interne, sans corps ni code du contrat.
func TestRequestEncounterStorageFailure(t *testing.T) {
	f := newFixture(t)
	f.store.fail["Issue"] = errBoom
	if out, err := f.call(t, f.HandleRequestEncounter, player, `{"playable_area_m2":12,"device_tier":"A"}`); err == nil || out != nil {
		t.Errorf("réponse %v, erreur %v ; attendu une panne interne", out, err)
	}
}
