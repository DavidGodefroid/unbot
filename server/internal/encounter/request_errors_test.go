package encounter

import (
	"fmt"
	"strings"
	"testing"
	"time"
)

func TestRequestEncounterInvalidArgument(t *testing.T) {
	payloads := []string{
		``, `{}`,
		`{"cell":"` + sampleCell + `","device_tier":"A"}`,                               // surface absente
		`{"playable_area_m2":0,"device_tier":"A"}`,                                      // nulle
		`{"playable_area_m2":-3,"device_tier":"A"}`,                                     // négative
		`{"playable_area_m2":1e-60,"device_tier":"A"}`,                                  // nulle en simple précision
		`{"playable_area_m2":1e39,"device_tier":"A"}`,                                   // infinie en simple précision
		`{"playable_area_m2":1e999,"device_tier":"A"}`,                                  // hors des nombres JSON représentables
		`{"playable_area_m2":"34.5","device_tier":"A"}`,                                 // mauvais type
		`{"playable_area_m2":34.5}`,                                                     // niveau d'appareil absent
		`{"playable_area_m2":34.5,"device_tier":"D"}`,                                   //
		`{"playable_area_m2":34.5,"device_tier":"a"}`,                                   // casse
		`{"playable_area_m2":34.5,"DEVICE_TIER":"A"}`,                                   // nom de champ sensible à la casse
		`{"cell":"881f1d48a3fffff","playable_area_m2":34.5,"device_tier":"A"}`,          // résolution 8
		`{"cell":"48.8566,2.3522","playable_area_m2":34.5,"device_tier":"A"}`,           // coordonnées
		`{"cell":12,"playable_area_m2":34.5,"device_tier":"A"}`,                         //
		`{"cell":"` + sampleCell + `","playable_area_m2":34.5,"device_tier":["A","B"]}`, //
	}
	f := newFixture(t)
	for _, payload := range payloads {
		out, err := f.call(t, f.HandleRequestEncounter, player, payload)
		if err != nil || code(out) != "INVALID_ARGUMENT" {
			t.Errorf("entrée %s : %v, %v ; attendu INVALID_ARGUMENT", payload, out, err)
		}
	}
	if len(f.store.records) != 0 {
		t.Errorf("%d rencontre(s) enregistrée(s) malgré les erreurs", len(f.store.records))
	}
}

// 30 demandes par heure et par compte : la 31e est refusée, un autre compte n'est pas
// touché, et la fenêtre glisse.
func TestRequestEncounterRateLimited(t *testing.T) {
	f := newFixture(t)
	const payload = `{"playable_area_m2":12,"device_tier":"A"}`
	seeds := map[string]bool{}
	for i := range 30 {
		out, err := f.call(t, f.HandleRequestEncounter, player, payload)
		if err != nil || code(out) != "" {
			t.Fatalf("demande n° %d : %v, %v", i+1, out, err)
		}
		seeds[fmt.Sprint(out["seed"])] = true
		// Terminée : la demande suivante en crée une autre au lieu de redélivrer celle-ci.
		f.store.records[out["encounter_id"].(string)].Status = StatusCompleted
		f.now = f.now.Add(time.Minute)
	}
	if len(seeds) != 30 {
		t.Errorf("%d graines distinctes sur 30 demandes", len(seeds))
	}
	if out, err := f.call(t, f.HandleRequestEncounter, player, payload); err != nil || code(out) != "RATE_LIMITED" || len(f.store.records) != 30 {
		t.Fatalf("31e demande : %v, %v, %d lignes", out, err, len(f.store.records))
	}
	if out, _ := f.call(t, f.HandleRequestEncounter, otherUser, payload); code(out) != "" {
		t.Errorf("autre compte : %v", out)
	}
	f.now = f.now.Add(30*time.Minute + time.Second) // la première demande a plus d'une heure
	out, _ := f.call(t, f.HandleRequestEncounter, player, payload)
	if code(out) != "" {
		t.Errorf("après une heure : %v", out)
	}
	// Redemander la rencontre en cours ne compte pas : elle est redélivrée, même à la limite.
	for range 5 {
		if again, _ := f.call(t, f.HandleRequestEncounter, player, payload); again["encounter_id"] != out["encounter_id"] {
			t.Errorf("redemande à la limite : %v", again)
		}
	}
	f.store.records[out["encounter_id"].(string)].Status = StatusCompleted
	if out, _ := f.call(t, f.HandleRequestEncounter, player, payload); code(out) != "RATE_LIMITED" {
		t.Errorf("fenêtre glissante : une seule place libérée, réponse %v", out)
	}
}

func TestRequestEncounterCommonErrorsAndFailures(t *testing.T) {
	const payload = `{"cell":"` + sampleCell + `","playable_area_m2":12,"device_tier":"A"}`
	f := newFixture(t)
	if out, _ := f.call(t, f.HandleRequestEncounter, "", payload); code(out) != "UNAUTHENTICATED" {
		t.Errorf("sans session : %v", out)
	}
	if out, _ := f.call(t, f.HandleRequestEncounter, player, `{"api_version":"2.0"}`); code(out) != "VERSION_MISMATCH" {
		t.Errorf("autre majeur : %v", out)
	}
	breakers := map[string]func(*fixture){
		"joueur":      func(f *fixture) { f.store.fail["Player"] = errBoom },
		"en cours":    func(f *fixture) { f.store.fail["Issued"] = errBoom },
		"compte":      func(f *fixture) { f.store.fail["IssuedSince"] = errBoom },
		"insertion":   func(f *fixture) { f.store.fail["Insert"] = errBoom },
		"validation":  func(f *fixture) { f.store.fail["Commit"] = errBoom },
		"cellule":     func(f *fixture) { f.cells.fail = errBoom },
		"stockage":    func(f *fixture) { f.store.fail["Tx"] = errBoom },
		"graine":      func(f *fixture) { f.Entropy = strings.NewReader("") },
		"identifiant": func(f *fixture) { f.Entropy = strings.NewReader("12345678") },
		"réglages":    func(f *fixture) { f.Balance.Spawn.Threat.DefaultWithoutLocation, f.cells.threat = 0, 0 },
	}
	for label, breakIt := range breakers {
		f := newFixture(t)
		breakIt(f)
		if out, err := f.call(t, f.HandleRequestEncounter, player, payload); err == nil || len(f.store.records) != 0 || len(f.store.players) != 0 {
			t.Errorf("%s en panne : réponse %v, %d rencontre(s) ; attendu une panne interne sans rien d'écrit", label, out, len(f.store.records))
		}
	}
}
