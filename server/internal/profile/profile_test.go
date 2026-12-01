package profile

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"strings"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/progression"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// fakeStore garde les objets en mémoire, avec une version qui change à chaque écriture.
// raceValue simule un autre appel qui écrit le profil entre la lecture et l'écriture.
type fakeStore struct {
	objects           map[string]Object
	writes            int
	raceValue         string
	readErr, writeErr error
}

func (f *fakeStore) Read(_ context.Context, userID string) (Object, bool, error) {
	object, found := f.objects[userID]
	return object, found, f.readErr
}

func (f *fakeStore) Write(_ context.Context, userID, value, ifVersion string) error {
	f.writes++
	if f.writeErr != nil {
		return f.writeErr
	}
	if f.raceValue != "" {
		f.objects[userID] = Object{Value: f.raceValue, Version: "course", ServerOnly: true}
		f.raceValue = ""
		return ErrConflict
	}
	if f.objects[userID].Version != ifVersion {
		return ErrConflict
	}
	f.objects[userID] = Object{Value: value, Version: fmt.Sprint("v", f.writes), ServerOnly: true}
	return nil
}

// trusted pose un objet écrit par le serveur.
func trusted(value string) map[string]Object {
	return map[string]Object{"u1": {Value: value, Version: "v0", ServerOnly: true}}
}

type fakeAccounts struct {
	name string
	err  error
}

func (f fakeAccounts) DisplayName(context.Context, string) (string, error) { return f.name, f.err }

func newService(store *fakeStore) *Service {
	if store.objects == nil {
		store.objects = map[string]Object{}
	}
	table := progression.New(300, 30, map[string]int{"PISTOL": 1, "ASSAULT_RIFLE": 3, "SNIPER_RIFLE": 8})
	return &Service{Store: store, Accounts: fakeAccounts{name: "Pseudo"}, Table: table}
}

// call passe par l'enveloppe commune, comme le fera Nakama.
func call(t *testing.T, s *Service, userID, payload string) string {
	t.Helper()
	body, err := rpc.Call(context.Background(), s.HandleGetProfile, userID, payload)
	if err != nil {
		t.Fatalf("panne interne : %v", err)
	}
	return body
}

func TestGetProfileCreatesOnFirstCall(t *testing.T) {
	store := &fakeStore{}
	s := newService(store)
	want := `{"api_version":"1.0","user_id":"u1","display_name":"Pseudo","level":1,"xp":0,` +
		`"xp_next_level":300,"unlocked_weapons":["PISTOL"],"best_streak":0,"total_kills":0,` +
		`"excluded_from_leaderboards":false}`
	for range 2 {
		if got := call(t, s, "u1", "{}"); got != want {
			t.Fatalf("corps = %s\nattendu %s", got, want)
		}
	}
	if store.writes != 1 {
		t.Errorf("%d écritures pour deux appels, attendu 1", store.writes)
	}
	// Champs du modèle de données (docs/spec.md, section 6) et série en cours, tenue par
	// le serveur pour rpc_request_encounter et rpc_complete_encounter ; rien d'autre.
	var stored map[string]json.RawMessage
	if err := json.Unmarshal([]byte(store.objects["u1"].Value), &stored); err != nil {
		t.Fatal(err)
	}
	fields := []string{"xp", "level", "unlocked_weapons", "best_streak", "total_kills", "settings", "excluded_from_leaderboards", "streak"}
	if len(stored) != len(fields) {
		t.Errorf("objet stocké : %s", store.objects["u1"].Value)
	}
	for _, field := range fields {
		if _, ok := stored[field]; !ok {
			t.Errorf("champ %s absent de l'objet stocké", field)
		}
	}
}

func TestGetProfileExistingPlayer(t *testing.T) {
	// L'exemple de docs/rpc.md ; niveau et armes stockés périmés : l'expérience fait foi.
	store := &fakeStore{objects: trusted(`{"xp":1240,"level":1,"unlocked_weapons":["PISTOL"],
		"best_streak":310,"total_kills":57,"settings":{"haptics":false},"futur_champ":1}`)}
	want := `{"api_version":"1.0","user_id":"u1","display_name":"Pseudo","level":3,"xp":1240,` +
		`"xp_next_level":1800,"unlocked_weapons":["PISTOL","ASSAULT_RIFLE"],"best_streak":310,` +
		`"total_kills":57,"excluded_from_leaderboards":false}`
	if got := call(t, newService(store), "u1", `{"api_version":"1.3","inconnu":true}`); got != want {
		t.Errorf("corps = %s\nattendu %s", got, want)
	}
}

func TestGetProfileMaxLevelAndExclusion(t *testing.T) {
	store := &fakeStore{objects: trusted(`{"xp":130500,"excluded_from_leaderboards":true}`)}
	got := call(t, newService(store), "u1", "")
	if strings.Contains(got, "xp_next_level") || !strings.Contains(got, `"level":30,"xp":130500,`) ||
		!strings.Contains(got, `"unlocked_weapons":["PISTOL","ASSAULT_RIFLE","SNIPER_RIFLE"]`) ||
		!strings.Contains(got, `"excluded_from_leaderboards":true`) {
		t.Errorf("corps au niveau maximal : %s", got)
	}
}

func TestGetProfileContractErrors(t *testing.T) {
	cases := []struct {
		userID, payload string
		want            rpc.Code
	}{
		{"", "{}", rpc.Unauthenticated},
		{"u1", `{"api_version":"2.0"}`, rpc.VersionMismatch},
		{"u1", `{`, rpc.InvalidArgument}, // règle commune : entrée qui n'est pas du JSON
	}
	for _, tc := range cases {
		store := &fakeStore{}
		body := call(t, newService(store), tc.userID, tc.payload)
		if !strings.HasPrefix(body, `{"error":{"code":"`+string(tc.want)+`"`) {
			t.Errorf("entrée %q, joueur %q : %s, attendu %s", tc.payload, tc.userID, body, tc.want)
		}
		if len(store.objects) != 0 {
			t.Errorf("entrée %q : un profil a été créé malgré l'erreur", tc.payload)
		}
	}
}

func TestLoadConcurrentCreation(t *testing.T) {
	store := &fakeStore{raceValue: `{"xp":300}`}
	stored, err := newService(store).Load(context.Background(), "u1")
	if err != nil || stored.XP != 300 {
		t.Errorf("profil = %+v, %v ; attendu celui écrit par l'appel concurrent", stored, err)
	}
}

// Un objet que le serveur n'a pas écrit, ou au contenu invalide, est remplacé par un profil neuf.
func TestUntrustedOrInvalidProfileIsRecreated(t *testing.T) {
	const forged = `{"xp":130500,"level":30,"unlocked_weapons":["SNIPER_RIFLE"],"best_streak":999999,"total_kills":99999}`
	cases := map[string]Object{
		"écrit par un client":         {Value: forged, Version: "v0", ServerOnly: false},
		"expérience négative":         {Value: `{"xp":-1}`, Version: "v0", ServerOnly: true},
		"série négative":              {Value: `{"xp":10,"best_streak":-5}`, Version: "v0", ServerOnly: true},
		"kills négatifs":              {Value: `{"xp":10,"total_kills":-1}`, Version: "v0", ServerOnly: true},
		"expérience de mauvais type":  {Value: `{"xp":"beaucoup"}`, Version: "v0", ServerOnly: true},
		"contenu qui n'est pas objet": {Value: `[1,2]`, Version: "v0", ServerOnly: true},
	}
	for label, object := range cases {
		store := &fakeStore{objects: map[string]Object{"u1": object}}
		s := newService(store)
		var warnings []string
		s.Warn = func(format string, args ...any) { warnings = append(warnings, fmt.Sprintf(format, args...)) }
		body := call(t, s, "u1", "{}")
		if !strings.Contains(body, `"level":1,"xp":0,"xp_next_level":300,"unlocked_weapons":["PISTOL"],"best_streak":0,"total_kills":0`) {
			t.Errorf("%s : %s, attendu un profil neuf", label, body)
		}
		replaced := store.objects["u1"]
		if !replaced.ServerOnly || !strings.Contains(replaced.Value, `"xp":0`) || len(warnings) != 1 {
			t.Errorf("%s : objet après l'appel %+v, avertissements %q", label, replaced, warnings)
		}
	}
}

func TestInternalFailures(t *testing.T) {
	boom := errors.New("panne")
	cases := map[string]func(*Service, *fakeStore){
		"lecture":          func(_ *Service, st *fakeStore) { st.readErr = boom },
		"écriture":         func(_ *Service, st *fakeStore) { st.writeErr = boom },
		"compte":           func(s *Service, _ *fakeStore) { s.Accounts = fakeAccounts{err: boom} },
		"conflits répétés": func(_ *Service, st *fakeStore) { st.writeErr = ErrConflict },
	}
	for label, breakIt := range cases {
		store := &fakeStore{}
		s := newService(store)
		breakIt(s, store)
		body, err := rpc.Call(context.Background(), s.HandleGetProfile, "u1", "{}")
		if err == nil || body != "" {
			t.Errorf("%s : corps %q, erreur %v ; attendu une panne interne sans corps", label, body, err)
		}
	}
}
