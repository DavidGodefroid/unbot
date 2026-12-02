package module

import (
	"context"
	"database/sql"
	"database/sql/driver"
	"errors"
	"fmt"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/leaderboard"
	"github.com/davidgodefroid/unbot/server/internal/profile"
	"github.com/davidgodefroid/unbot/server/internal/progression"
)

type (
	writeHook   = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.WriteStorageObjectsRequest) (*api.WriteStorageObjectsRequest, error)
	deleteHook  = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, *api.DeleteStorageObjectsRequest) (*api.DeleteStorageObjectsRequest, error)
	accountHook = func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule) error
)

type fakeRegistrar struct {
	rpcs         map[string]RPCFunc
	beforeWrite  writeHook
	beforeDelete deleteHook
	afterAccount accountHook
	failWith     error
	failHooks    error
	failAccount  error
	matches      []string
	failMatch    error
	shutdown     func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule)
	// hooks garde les autres hooks par nom de méthode (Register…) ; failHook fait échouer
	// l'enregistrement de celui qui porte ce nom.
	hooks    map[string]any
	failHook string
}

// keep note un hook enregistré sous le nom de sa méthode d'enregistrement.
func (f *fakeRegistrar) keep(name string, fn any) error {
	if f.hooks == nil {
		f.hooks = map[string]any{}
	}
	f.hooks[name] = fn
	if name == f.failHook {
		return errors.New("enregistrement refusé : " + name)
	}
	return nil
}

func (f *fakeRegistrar) RegisterAfterDeleteAccount(fn accountHook) error {
	f.afterAccount = fn
	return f.failAccount
}

func (f *fakeRegistrar) RegisterRpc(id string, fn RPCFunc) error { //nolint:revive // nom imposé par Nakama
	f.rpcs[id] = fn
	return f.failWith
}

func (f *fakeRegistrar) RegisterMatch(name string, fn MatchFactory) error {
	f.matches = append(f.matches, name)
	_ = fn
	return f.failMatch
}

func (f *fakeRegistrar) RegisterShutdown(fn func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule)) error {
	f.shutdown = fn
	return nil
}

func (f *fakeRegistrar) RegisterBeforeWriteStorageObjects(fn writeHook) error {
	f.beforeWrite = fn
	return f.failHooks
}

func (f *fakeRegistrar) RegisterBeforeDeleteStorageObjects(fn deleteHook) error {
	f.beforeDelete = fn
	return f.failHooks
}

// fakeLogger garde les lignes journalisées, préfixées par leur niveau.
type fakeLogger struct {
	mu    sync.Mutex
	lines []string
}

func (l *fakeLogger) log(level, format string, v ...any) {
	l.mu.Lock()
	defer l.mu.Unlock()
	l.lines = append(l.lines, level+" "+fmt.Sprintf(format, v...))
}
func (l *fakeLogger) Debug(format string, v ...any)            { l.log("DEBUG", format, v...) }
func (l *fakeLogger) Info(format string, v ...any)             { l.log("INFO", format, v...) }
func (l *fakeLogger) Warn(format string, v ...any)             { l.log("WARN", format, v...) }
func (l *fakeLogger) Error(format string, v ...any)            { l.log("ERROR", format, v...) }
func (l *fakeLogger) WithField(string, any) runtime.Logger     { return l }
func (l *fakeLogger) WithFields(map[string]any) runtime.Logger { return l }
func (l *fakeLogger) Fields() map[string]any                   { return nil }
func (l *fakeLogger) contains(part string) bool {
	l.mu.Lock()
	defer l.mu.Unlock()
	return strings.Contains(strings.Join(l.lines, "\n"), part)
}

// brokenDB est une base dont toute connexion échoue : les tests unitaires n'ont pas de
// PostgreSQL, les requêtes réelles sont couvertes par les tests d'intégration.
type brokenDB struct{}

var errNoDatabase = errors.New("pas de base en test unitaire")

func (brokenDB) Connect(context.Context) (driver.Conn, error) { return nil, errNoDatabase }
func (brokenDB) Driver() driver.Driver                        { return nil }

type fixture struct {
	nk     *fakeNakama
	reg    *fakeRegistrar
	logger *fakeLogger
}

func initModule(t *testing.T, dir string, setup ...func(*fakeRegistrar)) (fixture, error) {
	t.Helper()
	f := fixture{
		nk:     &fakeNakama{objects: map[string]*runtime.StorageWrite{}, user: &api.User{Username: "généré", DisplayName: "Pseudo"}},
		reg:    &fakeRegistrar{rpcs: map[string]RPCFunc{}},
		logger: &fakeLogger{},
	}
	for _, fn := range setup {
		fn(f.reg)
	}
	ctx, cancel := context.WithCancel(context.Background())
	t.Cleanup(cancel)
	getenv := func(key string) string { return map[string]string{balance.DirEnv: dir}[key] }
	return f, Init(ctx, f.logger, sql.OpenDB(brokenDB{}), f.nk, f.reg, getenv)
}

func (f fixture) call(t *testing.T, id, user, payload string) (string, error) {
	t.Helper()
	ctx := context.Background()
	if user != "" {
		ctx = context.WithValue(ctx, runtime.RUNTIME_CTX_USER_ID, user) //nolint:revive,staticcheck // clé imposée par Nakama
	}
	fn, found := f.reg.rpcs[id]
	if !found {
		t.Fatalf("RPC %s non enregistré", id)
	}
	return fn(ctx, f.logger, nil, nil, payload)
}

func TestInitRegistersRPCs(t *testing.T) {
	f, err := initModule(t, "../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	if len(f.reg.rpcs) != 8 || len(f.reg.matches) != 1 || f.reg.beforeWrite == nil || f.reg.beforeDelete == nil || f.reg.shutdown == nil || !f.logger.contains("INFO module Unbot chargé : API 1.0") {
		t.Errorf("%d RPC enregistrés, journal %q", len(f.reg.rpcs), f.logger.lines)
	}

	// Le profil qui fait foi est en SQL (player_state) : sans base, en test unitaire,
	// rpc_get_profile est une panne interne. Sa réponse est vérifiée dans le paquet profile
	// et de bout en bout (itest).
	if body, err := f.call(t, "rpc_get_profile", userID, ""); err == nil || body != "" ||
		!f.logger.contains("ERROR rpc_get_profile : panne interne : encounter: état du joueur") {
		t.Errorf("rpc_get_profile sans base : %s, %v, journal %q", body, err, f.logger.lines)
	}

	for id, payload := range map[string]string{"rpc_get_profile": `{}`, "rpc_enter_cell": `{"cell":"891f1d48a37ffff"}`, "rpc_request_encounter": `{"playable_area_m2":12,"device_tier":"A"}`,
		"rpc_complete_encounter": `{"encounter_id":"7c9e6679-7425-40de-944b-e07fc1f90ae7","duration_ms":1,"shots_fired":1}`, "rpc_get_leaderboard": `{"kind":"WEEKLY"}`, "rpc_export_data": `{}`} {
		if body, err := f.call(t, id, "", payload); err != nil || !strings.Contains(body, `"code":"UNAUTHENTICATED"`) {
			t.Errorf("%s sans session : %s, %v", id, body, err)
		}
		if body, err := f.call(t, id, userID, `{"api_version":"3.1"}`); err != nil || !strings.Contains(body, `"code":"VERSION_MISMATCH"`) {
			t.Errorf("%s avec un autre majeur : %s, %v", id, body, err)
		}
	}
	if body, err := f.call(t, "rpc_enter_cell", userID, `{"cell":"881f1d48a3fffff"}`); err != nil || !strings.Contains(body, `"code":"INVALID_ARGUMENT"`) {
		t.Errorf("rpc_enter_cell en résolution 8 : %s, %v", body, err)
	}
	if body, err := f.call(t, "rpc_request_encounter", userID, `{"playable_area_m2":12,"device_tier":"Z"}`); err != nil || !strings.Contains(body, `"code":"INVALID_ARGUMENT"`) {
		t.Errorf("rpc_request_encounter avec un niveau d'appareil inconnu : %s, %v", body, err)
	}
	// Entrée valide : la demande va jusqu'à la base, absente en test unitaire.
	if body, err := f.call(t, "rpc_request_encounter", userID, `{"playable_area_m2":12,"device_tier":"A"}`); err == nil || body != "" ||
		!f.logger.contains("ERROR rpc_request_encounter : panne interne : encounter: demande") {
		t.Errorf("rpc_request_encounter sans base : %s, %v, journal %q", body, err, f.logger.lines)
	}
	if body, err := f.call(t, "rpc_complete_encounter", userID, `{"encounter_id":"7c9e6679-7425-40de-944b-e07fc1f90ae7","duration_ms":1,"shots_fired":1}`); err == nil || body != "" ||
		!f.logger.contains("ERROR rpc_complete_encounter : panne interne : encounter: complétion") {
		t.Errorf("rpc_complete_encounter sans base : %s, %v", body, err)
	}
	// L'export lit la base, absente en test unitaire : sa réponse est vérifiée dans le
	// paquet encounter et de bout en bout (itest).
	if body, err := f.call(t, "rpc_export_data", userID, `{}`); err == nil || body != "" ||
		!f.logger.contains("ERROR rpc_export_data : panne interne : encounter: export") {
		t.Errorf("rpc_export_data sans base : %s, %v", body, err)
	}
	// Les classements sont créés au chargement et lus par rpc_get_leaderboard.
	if err := (boards{f.nk}).Write(context.Background(), leaderboard.BestStreak, userID, 51); err != nil {
		t.Fatal(err)
	}
	want := `{"api_version":"1.0","kind":"BEST_STREAK","entries":[{"rank":1,"user_id":"` + userID + `","display_name":"joueur-` + userID + `","score":51}],` +
		`"own":{"rank":1,"user_id":"` + userID + `","display_name":"joueur-` + userID + `","score":51},"next_cursor":""}`
	if body, err := f.call(t, "rpc_get_leaderboard", userID, `{"kind":"BEST_STREAK"}`); err != nil || body != want {
		t.Errorf("rpc_get_leaderboard : %s, %v\nattendu %s", body, err, want)
	}
	if body, err := f.call(t, "rpc_get_leaderboard", userID, `{"kind":"WEEKLY","cursor":"x"}`); err != nil || !strings.Contains(body, `"code":"INVALID_ARGUMENT"`) {
		t.Errorf("rpc_get_leaderboard avec un curseur invalide : %s, %v", body, err)
	}
}

// Un profil posé par un client avant la mise en place des hooks n'est pas cru : la copie
// de player_state le remplace, réservée au serveur, sans rien en reprendre.
func TestForgedProfileIsReplacedAndLogged(t *testing.T) {
	nk := &fakeNakama{objects: map[string]*runtime.StorageWrite{}}
	logger := &fakeLogger{}
	nk.objects["profile/profile/"+userID] = &runtime.StorageWrite{
		Value: `{"xp":130500,"settings":{"triche":true}}`, Version: "client", PermissionRead: 1, PermissionWrite: 1,
	}
	profiles := &profile.Service{
		Store: profileStore{nk}, Table: progression.New(300, 30, map[string]int{"PISTOL": 1}),
		Warn: func(format string, args ...any) { logger.Warn(format, args...) },
	}
	if err := profiles.WriteProfile(context.Background(), &profile.State{UserID: userID, XP: 40}); err != nil {
		t.Fatal(err)
	}
	stored := nk.objects["profile/profile/"+userID]
	if stored.PermissionRead != 0 || stored.PermissionWrite != 0 || !strings.Contains(stored.Value, `"xp":40,"level":1,`) ||
		strings.Contains(stored.Value, "triche") || !logger.contains("WARN profil de "+userID+" rejeté et recréé") {
		t.Errorf("objet après la copie %+v, journal %q", stored, logger.lines)
	}
}

func TestInternalFailureHidesDetails(t *testing.T) {
	f, err := initModule(t, "../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	body, err := f.call(t, "rpc_enter_cell", userID, `{"cell":"891f1d48a37ffff"}`)
	var nakamaErr *runtime.Error
	if !errors.As(err, &nakamaErr) || nakamaErr.Code != 13 || body != "" || strings.Contains(nakamaErr.Message, "base") {
		t.Errorf("corps %q, erreur %#v ; attendu une erreur Nakama 13 sans détail", body, err)
	}
	if !f.logger.contains("ERROR rpc_enter_cell : panne interne") || !f.logger.contains(errNoDatabase.Error()) {
		t.Errorf("panne non journalisée : %q", f.logger.lines)
	}
	// La purge et la rétention lancées au démarrage échouent elles aussi sans arrêter le module.
	for _, want := range []string{
		"ERROR purge de cell_state", "ERROR rétention des rencontres : encounter: expiration", "encounter: effacement des cellules",
		"ERROR rattrapage des projections : encounter: file des projections",
	} {
		deadline := time.Now().Add(5 * time.Second)
		for !f.logger.contains(want) && time.Now().Before(deadline) {
			time.Sleep(5 * time.Millisecond)
		}
		if !f.logger.contains(want) {
			t.Errorf("échec non journalisé (%s) : %q", want, f.logger.lines)
		}
	}
}

func TestInitFailures(t *testing.T) {
	if _, err := initModule(t, t.TempDir()); err == nil || !strings.Contains(err.Error(), balance.DirEnv) {
		t.Errorf("dossier de réglages vide : %v", err)
	}
	f := fixture{reg: &fakeRegistrar{rpcs: map[string]RPCFunc{}, failWith: errors.New("refus")}, logger: &fakeLogger{}}
	getenv := func(string) string { return "../../../balance" }
	err := Init(context.Background(), f.logger, sql.OpenDB(brokenDB{}), &fakeNakama{}, f.reg, getenv)
	if err == nil || !strings.Contains(err.Error(), "rpc_get_profile") {
		t.Errorf("enregistrement refusé : %v", err)
	}
	f.reg = &fakeRegistrar{rpcs: map[string]RPCFunc{}, failHooks: errors.New("refus")}
	err = Init(context.Background(), f.logger, sql.OpenDB(brokenDB{}), &fakeNakama{}, f.reg, getenv)
	if err == nil || !strings.Contains(err.Error(), "protection du stockage") || len(f.reg.rpcs) != 0 {
		t.Errorf("hooks refusés : %v, %d RPC enregistrés malgré tout", err, len(f.reg.rpcs))
	}
	f.reg = &fakeRegistrar{rpcs: map[string]RPCFunc{}}
	err = Init(context.Background(), f.logger, sql.OpenDB(brokenDB{}), &fakeNakama{failBoards: errors.New("refus")}, f.reg, getenv)
	if err == nil || !strings.Contains(err.Error(), "classement weekly") || len(f.reg.rpcs) != 0 {
		t.Errorf("classements refusés : %v, %d RPC enregistrés malgré tout", err, len(f.reg.rpcs))
	}
}

func TestGetenv(t *testing.T) {
	t.Setenv("UNBOT_TEST_A", "processus")
	t.Setenv("UNBOT_TEST_B", "processus")
	env := map[string]string{"UNBOT_TEST_A": "runtime"}
	ctx := context.WithValue(context.Background(), runtime.RUNTIME_CTX_ENV, env) //nolint:revive,staticcheck // clé imposée par Nakama
	getenv := Getenv(ctx)
	if a, b, c := getenv("UNBOT_TEST_A"), getenv("UNBOT_TEST_B"), getenv("UNBOT_TEST_ABSENTE"); a != "runtime" || b != "processus" || c != "" {
		t.Errorf("Getenv = %q, %q, %q", a, b, c)
	}
	if got := Getenv(context.Background())("UNBOT_TEST_A"); got != "processus" {
		t.Errorf("sans environnement de runtime : %q", got)
	}
}

func TestEveryRunsNowThenOnEachTick(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	runs := make(chan struct{}, 100)
	done := make(chan struct{})
	go func() {
		every(ctx, time.Millisecond, func() { runs <- struct{}{} })
		close(done)
	}()
	for range 3 {
		select {
		case <-runs:
		case <-time.After(5 * time.Second):
			t.Fatal("la tâche n'a pas été relancée")
		}
	}
	cancel()
	select {
	case <-done:
	case <-time.After(5 * time.Second):
		t.Fatal("la boucle ne s'arrête pas avec le contexte")
	}
}
