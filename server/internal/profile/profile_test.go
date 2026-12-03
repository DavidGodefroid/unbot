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
	"github.com/davidgodefroid/unbot/server/internal/score"
)

// fakeStates rend l'état d'un joueur comme player_state : créé vide au premier appel.
type fakeStates struct {
	states map[string]*State
	loads  int
	err    error
}

func (f *fakeStates) LoadState(_ context.Context, userID string) (*State, error) {
	f.loads++
	if f.err != nil {
		return nil, f.err
	}
	if f.states == nil {
		f.states = map[string]*State{}
	}
	if _, found := f.states[userID]; !found {
		f.states[userID] = &State{UserID: userID}
	}
	return f.states[userID], nil
}

// fakeStore garde les objets en mémoire.
type fakeStore struct {
	objects           map[string]Object
	writes            int
	readErr, writeErr error
}

func (f *fakeStore) Read(_ context.Context, userID string) (Object, bool, error) {
	object, found := f.objects[userID]
	return object, found, f.readErr
}

func (f *fakeStore) Write(_ context.Context, userID, value string) error {
	f.writes++
	if f.writeErr != nil {
		return f.writeErr
	}
	if f.objects == nil {
		f.objects = map[string]Object{}
	}
	f.objects[userID] = Object{Value: value, ServerOnly: true}
	return nil
}

type fakeAccounts struct {
	name string
	err  error
}

func (f fakeAccounts) DisplayName(context.Context, string) (string, error) { return f.name, f.err }

func newService(states *fakeStates, store *fakeStore) *Service {
	table := progression.New(300, 30, map[string]int{"PISTOL": 1, "ASSAULT_RIFLE": 3, "SNIPER_RIFLE": 8})
	return &Service{States: states, Store: store, Accounts: fakeAccounts{name: "Pseudo"}, Table: table}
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
	states := &fakeStates{}
	s := newService(states, &fakeStore{})
	want := `{"api_version":"1.0","user_id":"u1","display_name":"Pseudo","level":1,"xp":0,` +
		`"xp_next_level":300,"unlocked_weapons":["PISTOL"],"best_streak":0,"total_kills":0,` +
		`"excluded_from_leaderboards":false}`
	for range 2 {
		if got := call(t, s, "u1", "{}"); got != want {
			t.Fatalf("corps = %s\nattendu %s", got, want)
		}
	}
	if states.loads != 2 || len(states.states) != 1 {
		t.Errorf("%d lectures de l'état, %d joueur(s)", states.loads, len(states.states))
	}
}

func TestGetProfileExistingPlayer(t *testing.T) {
	// L'exemple de docs/rpc.md. Le profil est lu dans player_state : un objet de stockage
	// qui dirait autre chose est ignoré.
	states := &fakeStates{states: map[string]*State{"u1": {UserID: "u1", XP: 1240, BestStreak: 310, TotalKills: 57}}}
	store := &fakeStore{objects: map[string]Object{"u1": {Value: `{"xp":130500,"level":30,"best_streak":999999}`, ServerOnly: true}}}
	want := `{"api_version":"1.0","user_id":"u1","display_name":"Pseudo","level":3,"xp":1240,` +
		`"xp_next_level":1800,"unlocked_weapons":["PISTOL","ASSAULT_RIFLE"],"best_streak":310,` +
		`"total_kills":57,"excluded_from_leaderboards":false}`
	if got := call(t, newService(states, store), "u1", `{"api_version":"1.3","inconnu":true}`); got != want {
		t.Errorf("corps = %s\nattendu %s", got, want)
	}
	if store.writes != 0 {
		t.Errorf("rpc_get_profile a écrit %d fois dans le stockage", store.writes)
	}
}

func TestGetProfileMaxLevelAndExclusion(t *testing.T) {
	states := &fakeStates{states: map[string]*State{"u1": {UserID: "u1", XP: 130500, ExcludedFromLeaderboards: true}}}
	got := call(t, newService(states, &fakeStore{}), "u1", "")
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
		states := &fakeStates{}
		body := call(t, newService(states, &fakeStore{}), tc.userID, tc.payload)
		if !strings.HasPrefix(body, `{"error":{"code":"`+string(tc.want)+`"`) {
			t.Errorf("entrée %q, joueur %q : %s, attendu %s", tc.payload, tc.userID, body, tc.want)
		}
		if states.loads != 0 {
			t.Errorf("entrée %q : un profil a été créé malgré l'erreur", tc.payload)
		}
	}
}

// La copie dans le stockage : champs du modèle de données (docs/spec.md, section 6) et
// série en cours, recalculés à partir de l'état ; rien d'autre.
func TestWriteProfileCopiesTheState(t *testing.T) {
	store := &fakeStore{}
	s := newService(&fakeStates{}, store)
	state := &State{
		UserID: "u1", XP: 1240, BestStreak: 310, TotalKills: 57, ExcludedFromLeaderboards: true,
		Streak: score.Streak{Kills: 4, Score: 90, Groups: 1}, LoanedWeapons: []string{"SNIPER_RIFLE"},
	}
	for range 2 { // deux copies du même état : le même objet
		if err := s.WriteProfile(context.Background(), state); err != nil {
			t.Fatal(err)
		}
		want := `{"xp":1240,"level":3,"unlocked_weapons":["PISTOL","ASSAULT_RIFLE"],"best_streak":310,"total_kills":57,"settings":{},` +
			`"excluded_from_leaderboards":true,"streak":{"kills":4,"score":90,"groups":1},"loaned_weapons":["SNIPER_RIFLE"]}`
		if got := store.objects["u1"]; got.Value != want || !got.ServerOnly {
			t.Fatalf("objet = %+v\nattendu %s", got, want)
		}
	}
	// Un profil neuf : mêmes champs, sans armes prêtées.
	if err := s.WriteProfile(context.Background(), &State{UserID: "u2"}); err != nil {
		t.Fatal(err)
	}
	var stored map[string]json.RawMessage
	if err := json.Unmarshal([]byte(store.objects["u2"].Value), &stored); err != nil {
		t.Fatal(err)
	}
	fields := []string{"xp", "level", "unlocked_weapons", "best_streak", "total_kills", "settings", "excluded_from_leaderboards", "streak"}
	if len(stored) != len(fields) || string(stored["level"]) != "1" {
		t.Errorf("objet stocké : %s", store.objects["u2"].Value)
	}
	for _, field := range fields {
		if _, ok := stored[field]; !ok {
			t.Errorf("champ %s absent de l'objet stocké", field)
		}
	}
	// Les réglages, que player_state ne porte pas, sont repris de l'objet en place.
	store.objects["u1"] = Object{Value: `{"xp":5,"settings":{"haptics":false},"futur_champ":1}`, ServerOnly: true}
	if err := s.WriteProfile(context.Background(), state); err != nil || !strings.Contains(store.objects["u1"].Value, `"xp":1240,`) ||
		!strings.Contains(store.objects["u1"].Value, `"settings":{"haptics":false}`) || strings.Contains(store.objects["u1"].Value, "futur_champ") {
		t.Errorf("objet après la copie : %s, %v", store.objects["u1"].Value, err)
	}
}

// Un objet que le serveur n'a pas écrit, ou au contenu illisible, n'est pas cru : il est
// remplacé par la copie de l'état, sans rien en reprendre.
func TestUntrustedOrInvalidObjectIsReplaced(t *testing.T) {
	const forged = `{"xp":130500,"level":30,"unlocked_weapons":["SNIPER_RIFLE"],"best_streak":999999,"total_kills":99999,"settings":{"triche":true}}`
	cases := map[string]Object{
		"écrit par un client":         {Value: forged, ServerOnly: false},
		"expérience de mauvais type":  {Value: `{"xp":"beaucoup","settings":{"triche":true}}`, ServerOnly: true},
		"contenu qui n'est pas objet": {Value: `[1,2]`, ServerOnly: true},
	}
	for label, object := range cases {
		store := &fakeStore{objects: map[string]Object{"u1": object}}
		s := newService(&fakeStates{}, store)
		var warnings []string
		s.Warn = func(format string, args ...any) { warnings = append(warnings, fmt.Sprintf(format, args...)) }
		if err := s.WriteProfile(context.Background(), &State{UserID: "u1", XP: 7}); err != nil {
			t.Fatal(err)
		}
		replaced := store.objects["u1"]
		if !replaced.ServerOnly || !strings.Contains(replaced.Value, `"xp":7,"level":1,`) || strings.Contains(replaced.Value, "triche") ||
			len(warnings) != 1 || !strings.Contains(warnings[0], "profil de u1 rejeté et recréé") {
			t.Errorf("%s : objet après la copie %+v, avertissements %q", label, replaced, warnings)
		}
		// Sans journal branché, le remplacement se fait quand même.
		s.Warn = nil
		store.objects["u1"] = object
		if err := s.WriteProfile(context.Background(), &State{UserID: "u1", XP: 7}); err != nil || !store.objects["u1"].ServerOnly {
			t.Errorf("%s, sans journal : %v", label, err)
		}
	}
	// Des réglages qui ne sont pas un objet ne sont pas repris non plus.
	store := &fakeStore{objects: map[string]Object{"u1": {Value: `{"settings":[1]}`, ServerOnly: true}}}
	if err := newService(&fakeStates{}, store).WriteProfile(context.Background(), &State{UserID: "u1"}); err != nil || !strings.Contains(store.objects["u1"].Value, `"settings":{}`) {
		t.Errorf("réglages en tableau : %s, %v", store.objects["u1"].Value, err)
	}
}

func TestEndStreakKeepsRecordsAndExperience(t *testing.T) {
	state := State{XP: 500, BestStreak: 90, TotalKills: 12, Streak: score.Streak{Kills: 4, Score: 90, Groups: 1}, LoanedWeapons: []string{"SNIPER_RIFLE"}}
	state.EndStreak()
	if state.Streak != (score.Streak{}) || state.LoanedWeapons != nil || state.XP != 500 || state.BestStreak != 90 || state.TotalKills != 12 {
		t.Errorf("après la fin de la série : %+v", state)
	}
}

// ADR 0016 : une série qui contient une rencontre de niveau D rend au record ce qu'elle y
// avait ajouté et n'y ajoute plus rien jusqu'à sa fin ; la série suivante est classée.
func TestUnrankedStreakLeavesTheRecord(t *testing.T) {
	state := State{BestStreak: 50, Streak: score.Streak{Score: 40}}
	state.KeepBest() // sous le record : rien
	state.Streak.Score = 70
	state.KeepBest()
	state.Streak.Score = 80
	state.KeepBest()
	if state.BestStreak != 80 || state.BestStreakGain != 30 {
		t.Fatalf("série classée : %+v", state)
	}
	state.Unrank()
	state.Streak.Score = 120
	state.KeepBest()
	if state.BestStreak != 50 || state.BestStreakGain != 0 || !state.StreakUnranked {
		t.Errorf("série hors classement : %+v", state)
	}
	state.EndStreak()
	state.Streak.Score = 60
	state.KeepBest()
	if state.BestStreak != 60 || state.BestStreakGain != 10 || state.StreakUnranked {
		t.Errorf("série suivante : %+v", state)
	}
}

func TestInternalFailures(t *testing.T) {
	boom := errors.New("panne")
	gets := map[string]func(*Service, *fakeStates){
		"état":   func(_ *Service, st *fakeStates) { st.err = boom },
		"compte": func(s *Service, _ *fakeStates) { s.Accounts = fakeAccounts{err: boom} },
	}
	for label, breakIt := range gets {
		states := &fakeStates{}
		s := newService(states, &fakeStore{})
		breakIt(s, states)
		body, err := rpc.Call(context.Background(), s.HandleGetProfile, "u1", "{}")
		if err == nil || body != "" {
			t.Errorf("%s : corps %q, erreur %v ; attendu une panne interne sans corps", label, body, err)
		}
	}
	for label, store := range map[string]*fakeStore{"lecture": {readErr: boom}, "écriture": {writeErr: boom}} {
		if err := newService(&fakeStates{}, store).WriteProfile(context.Background(), &State{UserID: "u1"}); !errors.Is(err, boom) {
			t.Errorf("copie, %s en panne : %v", label, err)
		}
	}
}
