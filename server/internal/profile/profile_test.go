package profile

import (
	"context"
	"encoding/json"
	"errors"
	"strings"
	"testing"

	"github.com/davidgodefroid/unbot/server/internal/progression"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// fakeStore garde les profils en mémoire. raceValue simule un autre appel qui crée le
// profil entre la lecture et l'écriture.
type fakeStore struct {
	values             map[string]string
	creates            int
	raceValue          string
	readErr, createErr error
}

func (f *fakeStore) Read(_ context.Context, userID string) (string, bool, error) {
	value, found := f.values[userID]
	return value, found, f.readErr
}

func (f *fakeStore) Create(_ context.Context, userID, value string) error {
	f.creates++
	if f.createErr != nil {
		return f.createErr
	}
	if f.raceValue != "" {
		f.values[userID] = f.raceValue
		return ErrExists
	}
	if _, found := f.values[userID]; found {
		return ErrExists
	}
	f.values[userID] = value
	return nil
}

type fakeAccounts struct {
	name string
	err  error
}

func (f fakeAccounts) DisplayName(context.Context, string) (string, error) { return f.name, f.err }

func newService(store *fakeStore) *Service {
	if store.values == nil {
		store.values = map[string]string{}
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
	if store.creates != 1 {
		t.Errorf("%d créations pour deux appels, attendu 1", store.creates)
	}
	// Champs du modèle de données (docs/spec.md, section 6), rien d'autre.
	var stored map[string]json.RawMessage
	if err := json.Unmarshal([]byte(store.values["u1"]), &stored); err != nil {
		t.Fatal(err)
	}
	fields := []string{"xp", "level", "unlocked_weapons", "best_streak", "total_kills", "settings", "excluded_from_leaderboards"}
	if len(stored) != len(fields) {
		t.Errorf("objet stocké : %s", store.values["u1"])
	}
	for _, field := range fields {
		if _, ok := stored[field]; !ok {
			t.Errorf("champ %s absent de l'objet stocké", field)
		}
	}
}

func TestGetProfileExistingPlayer(t *testing.T) {
	// L'exemple de docs/rpc.md ; niveau et armes stockés périmés : l'expérience fait foi.
	store := &fakeStore{values: map[string]string{"u1": `{"xp":1240,"level":1,"unlocked_weapons":["PISTOL"],
		"best_streak":310,"total_kills":57,"settings":{"haptics":false},"futur_champ":1}`}}
	want := `{"api_version":"1.0","user_id":"u1","display_name":"Pseudo","level":3,"xp":1240,` +
		`"xp_next_level":1800,"unlocked_weapons":["PISTOL","ASSAULT_RIFLE"],"best_streak":310,` +
		`"total_kills":57,"excluded_from_leaderboards":false}`
	if got := call(t, newService(store), "u1", `{"api_version":"1.3","inconnu":true}`); got != want {
		t.Errorf("corps = %s\nattendu %s", got, want)
	}
}

func TestGetProfileMaxLevelAndExclusion(t *testing.T) {
	store := &fakeStore{values: map[string]string{"u1": `{"xp":130500,"excluded_from_leaderboards":true}`}}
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
		if len(store.values) != 0 {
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

func TestInternalFailures(t *testing.T) {
	boom := errors.New("panne")
	cases := map[string]func(*Service, *fakeStore){
		"lecture":          func(_ *Service, st *fakeStore) { st.readErr = boom },
		"création":         func(_ *Service, st *fakeStore) { st.createErr = boom },
		"compte":           func(s *Service, _ *fakeStore) { s.Accounts = fakeAccounts{err: boom} },
		"objet illisible":  func(_ *Service, st *fakeStore) { st.values["u1"] = `{"xp":"beaucoup"}` },
		"existant fantôme": func(_ *Service, st *fakeStore) { st.createErr = ErrExists },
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
