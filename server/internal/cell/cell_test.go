package cell

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/uber/h3-go/v4"

	"github.com/davidgodefroid/unbot/server/internal/balance"
	"github.com/davidgodefroid/unbot/server/internal/rpc"
	"github.com/davidgodefroid/unbot/server/internal/threat"
)

const sampleCell = "891f1d48a37ffff" // cellule d'exemple de docs/rpc.md

type row struct{ threat, kills int }

// memStore imite cell_state en mémoire, avec la même règle « premier arrivé » qu'en SQL.
type memStore struct {
	mu   sync.Mutex
	rows map[string]row
	err  error
}

func key(cell string, periodStart time.Time) string {
	return cell + "@" + periodStart.UTC().Format(time.RFC3339)
}

func (m *memStore) Kills(_ context.Context, cell string, periodStart time.Time) (int, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.rows[key(cell, periodStart)].kills, m.err
}

func (m *memStore) Ensure(_ context.Context, cell string, periodStart time.Time, level int) (int, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	k := key(cell, periodStart)
	if _, found := m.rows[k]; !found {
		m.rows[k] = row{threat: level}
	}
	return m.rows[k].threat, m.err
}

func (m *memStore) AddKills(_ context.Context, cell string, periodStart time.Time, kills int) error {
	m.mu.Lock()
	defer m.mu.Unlock()
	k := key(cell, periodStart)
	r, found := m.rows[k]
	if !found {
		return errors.New("ligne absente")
	}
	m.rows[k] = row{r.threat, r.kills + kills}
	return nil
}

func (m *memStore) PurgeBefore(_ context.Context, cutoff time.Time) (int64, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	var purged int64
	for k := range m.rows {
		start, _ := time.Parse(time.RFC3339, k[strings.Index(k, "@")+1:])
		if start.Before(cutoff) {
			delete(m.rows, k)
			purged++
		}
	}
	return purged, m.err
}

// newService rend un service réglé comme balance/ et une horloge que le test avance.
func newService(now string) (*Service, *memStore, *time.Time) {
	clock, err := time.Parse(time.RFC3339, now)
	if err != nil {
		panic(err)
	}
	store := &memStore{rows: map[string]row{}}
	loaded, err := balance.Load("../../../balance")
	if err != nil {
		panic(err)
	}
	return &Service{Store: store, Config: ConfigFrom(loaded, testSalt), Now: func() time.Time { return clock }}, store, &clock
}

// testSalt est le sel de la menace des tests : elle reste déterministe pour un sel donné.
const testSalt = "sel-de-test" // celui de threat.TestHashIsStable

// La menace servie est celle du sel du service (ADR 0013), pour chaque cellule.
func TestThreatUsesTheSalt(t *testing.T) {
	s, _, clock := newService("2026-12-01T12:10:00Z")
	cells, err := h3.CellFromString(sampleCell).GridDisk(3)
	if err != nil {
		t.Fatal(err)
	}
	for _, c := range cells {
		level, _, err := s.Threat(context.Background(), c.String())
		if want := threat.Base(testSalt, c.String(), threat.PeriodStart(*clock, 30*time.Minute), 1, 5); err != nil || level != want {
			t.Errorf("%s : menace %d (%v), attendu %d", c, level, err, want)
		}
	}
}

// Les réglages viennent de balance/ ; les valeurs attendues restent en clair ici.
func TestConfigFromBalance(t *testing.T) {
	s, _, _ := newService("2026-12-01T12:00:00Z")
	want := Config{MinThreat: 1, MaxThreat: 5, Period: 30 * time.Minute, KillsBonusThreshold: 50,
		H3Resolution: 9, Retention: time.Hour, Salt: testSalt} // ADR 0013 : une heure, deux périodes
	if s.Config != want {
		t.Errorf("réglages = %+v, attendu %+v", s.Config, want)
	}
}

func enter(t *testing.T, s *Service, userID, payload string) string {
	t.Helper()
	body, err := rpc.Call(context.Background(), s.HandleEnterCell, userID, payload)
	if err != nil {
		t.Fatalf("panne interne : %v", err)
	}
	return body
}

func TestEnterCellNominal(t *testing.T) {
	s, store, clock := newService("2026-12-01T12:10:00+00:00")
	// Menace 3 : valeur figée par threat.TestHashIsStable pour cette cellule et cette période.
	want := `{"api_version":"1.0","cell":"891f1d48a37ffff","threat_level":3,"period_ends_at":"2026-12-01T12:30:00Z"}`
	for _, userID := range []string{"u1", "u2", "u1"} { // deux joueurs, même menace
		if got := enter(t, s, userID, `{"cell":"891f1d48a37ffff","lat":48.85,"inconnu":1}`); got != want {
			t.Fatalf("corps = %s\nattendu %s", got, want)
		}
	}
	if len(store.rows) != 1 || store.rows[sampleCell+"@2026-12-01T12:00:00Z"] != (row{threat: 3}) {
		t.Errorf("cell_state = %v, attendu une seule ligne pour la période de 12:00", store.rows)
	}
	*clock = clock.Add(20 * time.Minute) // 12:30:00 pile : période suivante
	want = `{"api_version":"1.0","cell":"891f1d48a37ffff","threat_level":5,"period_ends_at":"2026-12-01T13:00:00Z"}`
	if got := enter(t, s, "u1", `{"cell":"891f1d48a37ffff"}`); got != want {
		t.Errorf("à 12:30:00 : %s\nattendu %s", got, want)
	}
}

func TestEnterCellErrors(t *testing.T) {
	origin := h3.CellFromString(sampleCell)
	parent, _ := origin.Parent(8)
	child, _ := origin.CenterChild(10)
	if len(parent.String()) != 15 || len(child.String()) != 15 {
		t.Fatalf("cellules de test inattendues : %s, %s", parent, child)
	}
	cases := []struct {
		label, userID, payload string
		want                   rpc.Code
	}{
		{"sans session", "", `{"cell":"891f1d48a37ffff"}`, rpc.Unauthenticated},
		{"version majeure", "u1", `{"cell":"891f1d48a37ffff","api_version":"2.0"}`, rpc.VersionMismatch},
		{"JSON invalide", "u1", `{"cell":`, rpc.InvalidArgument},
		{"cell absente", "u1", `{}`, rpc.InvalidArgument},
		{"cell vide", "u1", `{"cell":""}`, rpc.InvalidArgument},
		{"cell de mauvais type", "u1", `{"cell":617700169958293503}`, rpc.InvalidArgument},
		{"champ CELL, donc cell absente", "u1", `{"CELL":"891f1d48a37ffff"}`, rpc.InvalidArgument},
		{"trop courte", "u1", `{"cell":"891f1d48a37fff"}`, rpc.InvalidArgument},
		{"trop longue", "u1", `{"cell":"891f1d48a37fffff"}`, rpc.InvalidArgument},
		{"préfixe 0x", "u1", `{"cell":"0x891f1d48a37ffff"}`, rpc.InvalidArgument},
		{"majuscules", "u1", `{"cell":"891F1D48A37FFFF"}`, rpc.InvalidArgument},
		{"pas hexadécimal", "u1", `{"cell":"891f1d48a37fffg"}`, rpc.InvalidArgument},
		{"résolution 8", "u1", fmt.Sprintf(`{"cell":%q}`, parent), rpc.InvalidArgument},
		{"résolution 10", "u1", fmt.Sprintf(`{"cell":%q}`, child), rpc.InvalidArgument},
		{"index d'arête", "u1", `{"cell":"1191f1d48a37ffff"}`, rpc.InvalidArgument},
		{"chiffres hors cellule", "u1", `{"cell":"891f1d48a37fff7"}`, rpc.InvalidArgument},
		{"coordonnées", "u1", `{"cell":"48.8566,2.3522"}`, rpc.InvalidArgument},
	}
	for _, tc := range cases {
		t.Run(tc.label, func(t *testing.T) {
			s, store, _ := newService("2026-12-01T12:10:00Z")
			body := enter(t, s, tc.userID, tc.payload)
			if !strings.HasPrefix(body, `{"error":{"code":"`+string(tc.want)+`"`) {
				t.Errorf("corps %s, attendu %s", body, tc.want)
			}
			if len(store.rows) != 0 {
				t.Errorf("une ligne cell_state a été créée malgré l'erreur : %v", store.rows)
			}
		})
	}
}

func TestBonusFromPreviousPeriodKills(t *testing.T) {
	cases := []struct {
		kills int
		bonus bool
	}{{0, false}, {50, false}, {51, true}, {400, true}}
	for _, tc := range cases {
		// On cherche une période dont le tirage de base vaut 3 puis 5 (plafond).
		for _, base := range []int{3, 5} {
			s, _, clock := newService("2026-12-01T12:00:00Z")
			for threat.Base(testSalt, sampleCell, clock.Add(30*time.Minute), 1, 5) != base {
				*clock = clock.Add(30 * time.Minute)
			}
			if err := s.RecordKills(context.Background(), sampleCell, tc.kills, s.Now()); err != nil {
				t.Fatal(err)
			}
			*clock = clock.Add(30 * time.Minute)
			level, _, err := s.Threat(context.Background(), sampleCell)
			want := base
			if tc.bonus && base < 5 {
				want++
			}
			if err != nil || level != want {
				t.Errorf("%d kills, base %d : menace %d (%v), attendu %d", tc.kills, base, level, err, want)
			}
			// Les kills d'il y a deux périodes ne comptent plus.
			*clock = clock.Add(30 * time.Minute)
			level, _, _ = s.Threat(context.Background(), sampleCell)
			if want := threat.Base(testSalt, sampleCell, *clock, 1, 5); level != want {
				t.Errorf("deux périodes après %d kills : menace %d, attendu le tirage %d", tc.kills, level, want)
			}
		}
	}
}

func TestRecordKillsAccumulates(t *testing.T) {
	s, store, _ := newService("2026-12-01T12:29:59Z")
	for _, kills := range []int{20, 0, 31} {
		if err := s.RecordKills(context.Background(), sampleCell, kills, s.Now()); err != nil {
			t.Fatal(err)
		}
	}
	if got := store.rows[sampleCell+"@2026-12-01T12:00:00Z"].kills; got != 51 {
		t.Errorf("kills_in_period = %d, attendu 51", got)
	}
	if err := s.RecordKills(context.Background(), sampleCell, -1, s.Now()); err == nil {
		t.Error("nombre négatif accepté")
	}
	var contractErr *rpc.Error
	if err := s.RecordKills(context.Background(), "pas-une-cellule", 1, s.Now()); !errors.As(err, &contractErr) {
		t.Errorf("cellule invalide : %v", err)
	}
}

// Une rencontre validée juste après la frontière crédite la période du kill, et la menace
// déjà figée de la période en cours ne bouge plus.
func TestRecordKillsCreditsThePeriodOfTheKill(t *testing.T) {
	ctx := context.Background()
	s, store, clock := newService("2026-12-01T12:29:58Z")
	killedAt := *clock
	*clock = clock.Add(7 * time.Second) // 12:30:05 : la validation arrive après la frontière
	frozen, _, err := s.Threat(ctx, sampleCell)
	if err != nil {
		t.Fatal(err)
	}
	if err := s.RecordKills(ctx, sampleCell, 60, killedAt); err != nil {
		t.Fatal(err)
	}
	before, current := store.rows[sampleCell+"@2026-12-01T12:00:00Z"], store.rows[sampleCell+"@2026-12-01T12:30:00Z"]
	if before.kills != 60 || current.kills != 0 || len(store.rows) != 2 {
		t.Errorf("kills : %d à 12:00 et %d à 12:30, attendu 60 et 0 (%v)", before.kills, current.kills, store.rows)
	}
	if level, _, _ := s.Threat(ctx, sampleCell); level != frozen || frozen != threat.Base(testSalt, sampleCell, threat.PeriodStart(*clock, 30*time.Minute), 1, 5) {
		t.Errorf("menace de 12:30 passée de %d à %d : la valeur figée à la création fait foi", frozen, level)
	}
	// Un instant futur (horloge du client en avance) est ramené à l'heure du serveur.
	if err := s.RecordKills(ctx, sampleCell, 2, clock.Add(3*time.Hour)); err != nil {
		t.Fatal(err)
	}
	if got := store.rows[sampleCell+"@2026-12-01T12:30:00Z"].kills; got != 2 || len(store.rows) != 2 {
		t.Errorf("kill daté du futur : %d kills à 12:30, lignes %v", got, store.rows)
	}
}

func TestConcurrentCallsAgree(t *testing.T) {
	s, _, _ := newService("2026-12-01T12:10:00Z")
	levels := make(chan int, 64)
	var wg sync.WaitGroup
	for range cap(levels) {
		wg.Go(func() {
			level, _, err := s.Threat(context.Background(), sampleCell)
			if err != nil {
				level = -1
			}
			levels <- level
		})
	}
	wg.Wait()
	close(levels)
	for level := range levels {
		if level != 3 {
			t.Fatalf("un appel simultané a reçu %d, attendu 3 pour tous", level)
		}
	}
}

func TestPurge(t *testing.T) {
	s, store, _ := newService("2026-12-08T12:40:00Z")
	store.rows = map[string]row{
		"a@2026-12-08T11:30:00Z": {threat: 1}, // une heure et dix minutes : supprimée
		"b@2026-12-08T12:00:00Z": {threat: 2}, // période précédente, que la menace relit : gardée
		"c@2026-12-08T12:30:00Z": {threat: 3},
		"d@2026-12-01T12:30:00Z": {threat: 4}, // une semaine : supprimée
	}
	purged, err := s.Purge(context.Background())
	if err != nil || purged != 2 || len(store.rows) != 2 || store.rows["b@2026-12-08T12:00:00Z"].threat != 2 {
		t.Errorf("purge : %d lignes supprimées (%v), reste %v", purged, err, store.rows)
	}
}

func TestStoreFailuresAreInternal(t *testing.T) {
	s, store, _ := newService("2026-12-01T12:10:00Z")
	store.err = errors.New("base injoignable")
	body, err := rpc.Call(context.Background(), s.HandleEnterCell, "u1", `{"cell":"891f1d48a37ffff"}`)
	if !errors.Is(err, store.err) || body != "" {
		t.Errorf("corps %q, erreur %v ; attendu une panne interne", body, err)
	}
	if err := s.RecordKills(context.Background(), sampleCell, 1, s.Now()); !errors.Is(err, store.err) {
		t.Errorf("RecordKills : %v", err)
	}
}
