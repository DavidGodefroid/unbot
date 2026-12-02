package module

import (
	"context"
	"database/sql"
	"errors"
	"fmt"
	"strings"
	"testing"
	"time"

	"github.com/heroiclabs/nakama-common/api"
	"github.com/heroiclabs/nakama-common/runtime"
	"google.golang.org/protobuf/types/known/timestamppb"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
)

// fakePurger note les joueurs effacés et le contexte reçu.
type fakePurger struct {
	purged   []string
	canceled bool
	deadline bool
	fail     error
}

func (f *fakePurger) Purge(ctx context.Context, userID string) (int64, error) {
	f.purged = append(f.purged, userID)
	f.canceled = ctx.Err() != nil
	_, f.deadline = ctx.Deadline()
	return 7, f.fail
}

// Après la suppression d'un compte par l'API client, le hook efface les données de jeu du
// joueur lu dans le contexte, sans suivre la connexion du client. Un échec est journalisé
// et ne fait pas échouer la suppression, déjà faite : le nettoyage périodique reprendra.
func TestAccountDeletionHookPurgesThePlayer(t *testing.T) {
	reg, logger, purger := &fakeRegistrar{}, &fakeLogger{}, &fakePurger{}
	if err := registerAccountCleanup(reg, purger); err != nil || reg.afterAccount == nil {
		t.Fatalf("enregistrement : %v", err)
	}
	ctx, cancel := context.WithCancel(context.WithValue(context.Background(), runtime.RUNTIME_CTX_USER_ID, userID)) //nolint:revive,staticcheck // clé imposée par Nakama
	cancel()                                                                                                        // le client a déjà coupé
	if err := reg.afterAccount(ctx, logger, nil, nil); err != nil || len(purger.purged) != 1 || purger.purged[0] != userID || purger.canceled || !purger.deadline {
		t.Fatalf("hook : %v, effacés %v, contexte annulé %v, délai %v", err, purger.purged, purger.canceled, purger.deadline)
	}
	if !logger.contains("INFO compte supprimé : 7 ligne(s) de données de jeu effacée(s)") || logger.contains(userID) {
		t.Errorf("journal : %q", logger.lines)
	}
	purger.fail = errors.New("base injoignable")
	if err := reg.afterAccount(ctx, logger, nil, nil); err != nil || !logger.contains("ERROR compte supprimé, données de jeu à reprendre par le nettoyage : base injoignable") {
		t.Errorf("hook en panne : %v, journal %q", err, logger.lines)
	}
	// Sans joueur dans le contexte, rien n'est effacé.
	if err := reg.afterAccount(context.Background(), logger, nil, nil); err != nil || len(purger.purged) != 2 {
		t.Errorf("hook sans joueur : %v, effacés %v", err, purger.purged)
	}
	if err := registerAccountCleanup(&fakeRegistrar{failAccount: errors.New("refus")}, purger); err == nil {
		t.Error("enregistrement refusé sans erreur")
	}
}

// L'enregistrement du hook fait partie du chargement : sans lui, le module ne démarre pas,
// et le nettoyage des joueurs sans compte tourne dès le démarrage.
func TestInitRegistersAccountCleanup(t *testing.T) {
	f, err := initModule(t, "../../../balance")
	if err != nil || f.reg.afterAccount == nil {
		t.Fatalf("chargement : %v, hook %v", err, f.reg.afterAccount != nil)
	}
	// Sans base, en test unitaire : le hook journalise l'échec et rend la main.
	ctx := context.WithValue(context.Background(), runtime.RUNTIME_CTX_USER_ID, userID) //nolint:revive,staticcheck // clé imposée par Nakama
	if err := f.reg.afterAccount(ctx, f.logger, nil, nil); err != nil || !f.logger.contains("ERROR compte supprimé, données de jeu à reprendre par le nettoyage : encounter: effacement du joueur") {
		t.Errorf("hook sans base : %v, journal %q", err, f.logger.lines)
	}
	deadline := time.Now().Add(5 * time.Second)
	for !f.logger.contains("ERROR nettoyage des joueurs sans compte : encounter: recherche des joueurs sans compte") && time.Now().Before(deadline) {
		time.Sleep(5 * time.Millisecond)
	}
	if !f.logger.contains("ERROR nettoyage des joueurs sans compte") {
		t.Errorf("nettoyage périodique non lancé : %q", f.logger.lines)
	}
	reg := &fakeRegistrar{rpcs: map[string]RPCFunc{}, failAccount: errors.New("refus")}
	err = Init(context.Background(), f.logger, sql.OpenDB(brokenDB{}), &fakeNakama{}, reg, func(key string) string {
		return map[string]string{balance.DirEnv: "../../../balance", EnvMode: "development"}[key]
	})
	if err == nil || !strings.Contains(err.Error(), "suppression d'un compte") || len(reg.rpcs) != 0 {
		t.Errorf("hook refusé : %v, %d RPC enregistrés malgré tout", err, len(reg.rpcs))
	}
}

// Ce que l'export dit du compte (ADR 0013) : noms, dates, moyens de connexion nommés et
// nombre d'appareils. Aucun secret de connexion ne sort d'ici : ni identifiant d'appareil
// (qui, avec la clé publique du serveur, rouvre une session), ni identifiant Apple ou
// Google, ni adresse, ni identifiant libre, ni mot de passe.
func TestAccountForExportNamesLinksWithoutIdentifiers(t *testing.T) {
	created, updated := time.Date(2026, 12, 1, 9, 0, 0, 0, time.UTC), time.Date(2026, 12, 2, 9, 0, 0, 0, time.UTC)
	nk := &fakeNakama{account: &api.Account{
		User: &api.User{Username: "généré", CreateTime: timestamppb.New(created), UpdateTime: timestamppb.New(updated),
			AppleId: "apple-secret", GoogleId: "google-secret"},
		Devices:  []*api.AccountDevice{{Id: "appareil-secret"}, {Id: "appareil-secret-2"}},
		Email:    "courriel-secret@example.org",
		CustomId: "custom-secret",
	}}
	got, err := accounts{nk}.Account(context.Background(), userID)
	want := encounter.Account{
		Username: "généré", DisplayName: "généré", CreatedAt: created, UpdatedAt: updated, Linked: []string{"device", "apple", "google"},
		DeviceCount: 2,
	}
	if err != nil || fmt.Sprintf("%+v", got) != fmt.Sprintf("%+v", want) {
		t.Errorf("compte : %+v, %v ; attendu %+v", got, err, want)
	}
	for _, secret := range []string{"appareil-secret", "apple-secret", "google-secret", "courriel-secret", "custom-secret"} {
		if strings.Contains(fmt.Sprintf("%+v", got), secret) {
			t.Errorf("identifiant %q dans ce que l'export reçoit du compte : %+v", secret, got)
		}
	}
	nk.account = &api.Account{User: &api.User{Username: "généré", DisplayName: "Pseudo"}}
	if got, err := (accounts{nk}).Account(context.Background(), userID); err != nil || got.DisplayName != "Pseudo" || got.Linked == nil || len(got.Linked) != 0 || !got.CreatedAt.IsZero() {
		t.Errorf("compte sans moyen de connexion : %+v, %v", got, err)
	}
	nk.failWith = errors.New("panne")
	if _, err := (accounts{nk}).Account(context.Background(), userID); err == nil {
		t.Error("panne de Nakama sans erreur")
	}
}

// Un appel que le client a coupé n'est pas une panne : niveau debug, sans le texte de
// l'erreur (il peut porter une cellule), et code « Canceled » plutôt qu'« Internal ».
func TestClientCancellationIsNotLoggedAsAFailure(t *testing.T) {
	logger := &fakeLogger{}
	const cell = "891f1d48a37ffff"
	failing := func(err error) RPCFunc {
		return wrap("rpc_enter_cell", func(context.Context, string, []byte) (any, error) { return nil, err })
	}
	ctx, cancel := context.WithCancel(context.WithValue(context.Background(), runtime.RUNTIME_CTX_USER_ID, userID)) //nolint:revive,staticcheck // clé imposée par Nakama
	cancel()
	canceled := errors.Join(errors.New("cell: lecture de "+cell), context.Canceled)
	_, err := failing(canceled)(ctx, logger, nil, nil, `{}`)
	var nakamaErr *runtime.Error
	if !errors.As(err, &nakamaErr) || nakamaErr.Code != 1 || len(logger.lines) != 1 ||
		logger.lines[0] != "DEBUG rpc_enter_cell : appel annulé par le client avant la réponse" || logger.contains(cell) {
		t.Errorf("appel annulé : %#v, journal %q", err, logger.lines)
	}
	// La même erreur sans annulation du client (le contexte du RPC vit encore), ou une autre
	// erreur après l'annulation : ce sont des pannes, journalisées comme telles.
	live := context.WithValue(context.Background(), runtime.RUNTIME_CTX_USER_ID, userID) //nolint:revive,staticcheck // clé imposée par Nakama
	for label, call := range map[string]func() error{
		"annulation interne": func() error { _, err := failing(canceled)(live, logger, nil, nil, `{}`); return err },
		"autre panne": func() error {
			_, err := failing(errors.New("base injoignable"))(ctx, logger, nil, nil, `{}`)
			return err
		},
		"délai dépassé": func() error { _, err := failing(context.DeadlineExceeded)(ctx, logger, nil, nil, `{}`); return err },
	} {
		logger.lines = nil
		if err := call(); !errors.As(err, &nakamaErr) || nakamaErr.Code != 13 || !logger.contains("ERROR rpc_enter_cell : panne interne") {
			t.Errorf("%s : %#v, journal %q", label, err, logger.lines)
		}
	}
	// Une erreur du contrat reste une réponse, même si le client a coupé.
	logger.lines = nil
	refusing := wrap("rpc_enter_cell", func(context.Context, string, []byte) (any, error) {
		return nil, rpc.Errorf(rpc.InvalidArgument, "cell")
	})
	if body, err := refusing(ctx, logger, nil, nil, `{}`); err != nil || !strings.Contains(body, "INVALID_ARGUMENT") || len(logger.lines) != 0 {
		t.Errorf("erreur du contrat : %s, %v, journal %q", body, err, logger.lines)
	}
}

// Le nettoyage tourne dans la requête de suppression : Nakama ne rend pas une réponse
// écrite après 10 s (socket.write_timeout_ms). purgeTimeout reste en dessous, avec une
// marge d'au moins 2 s pour la suppression du compte par Nakama et l'écriture de la réponse.
func TestPurgeTimeoutStaysUnderNakamaWriteTimeout(t *testing.T) {
	const nakamaWriteTimeout, margin = 10 * time.Second, 2 * time.Second
	if purgeTimeout+margin > nakamaWriteTimeout {
		t.Errorf("purgeTimeout = %v : plus de %v - %v", purgeTimeout, nakamaWriteTimeout, margin)
	}
}

// Compte supprimé dont Nakama accepte encore la session : UNAUTHENTICATED sans appeler le
// handler ; une panne pendant l'appel d'un compte supprimé entre-temps aussi. Un compte
// présent, ou une lecture du compte en panne, laissent répondre le handler.
func TestGuardRefusesDeletedAccounts(t *testing.T) {
	present, readErr := true, error(nil)
	checks := 0
	exists := func(context.Context, string) (bool, error) {
		checks++
		return present, readErr
	}
	calls := 0
	var answer error
	handler := guard(func(context.Context, string, []byte) (any, error) {
		calls++
		if answer != nil {
			present = false // le compte disparaît pendant l'appel
		}
		return map[string]int{"ok": 1}, answer
	}, exists)
	run := func() (string, error) { return rpc.Call(context.Background(), handler, userID, `{}`) }
	if body, err := run(); err != nil || body != `{"api_version":"1.0","ok":1}` || calls != 1 || checks != 1 {
		t.Errorf("compte présent : %s, %v, %d appel(s), %d lecture(s)", body, err, calls, checks)
	}
	present = false
	if body, err := run(); err != nil || !strings.Contains(body, `"code":"UNAUTHENTICATED"`) || calls != 1 {
		t.Errorf("compte supprimé : %s, %v, %d appel(s) du handler", body, err, calls)
	}
	present, readErr = false, errors.New("base injoignable")
	if body, err := run(); err != nil || !strings.Contains(body, `"ok":1`) || calls != 2 {
		t.Errorf("lecture du compte en panne : %s, %v, %d appel(s)", body, err, calls)
	}
	present, readErr, answer = true, nil, errors.New("compte Nakama introuvable")
	if body, err := run(); err != nil || !strings.Contains(body, `"code":"UNAUTHENTICATED"`) || calls != 3 {
		t.Errorf("compte supprimé pendant l'appel : %s, %v", body, err)
	}
	// Une panne d'un compte qui existe reste une panne ; une erreur du contrat passe telle quelle.
	present = true
	handler = guard(func(context.Context, string, []byte) (any, error) { return nil, answer }, exists)
	if _, err := run(); err == nil {
		t.Error("panne d'un compte présent masquée")
	}
	answer = rpc.Errorf(rpc.InvalidArgument, "cell")
	if body, err := run(); err != nil || !strings.Contains(body, `"code":"INVALID_ARGUMENT"`) {
		t.Errorf("erreur du contrat : %s, %v", body, err)
	}
}
