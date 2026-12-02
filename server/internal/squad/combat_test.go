package squad

import (
	"testing"
	"time"

	"github.com/davidgodefroid/unbot/server/internal/balance"
)

func loadBalance(t *testing.T) *balance.Config {
	t.Helper()
	cfg, err := balance.Load("../../../balance")
	if err != nil {
		t.Fatal(err)
	}
	return cfg
}

// Mêmes vecteurs que WeaponDamageTests (Game.Core), puis l'arrondi de RoundDamage.
func TestShotDamageMatchesCore(t *testing.T) {
	cfg := loadBalance(t)
	cases := []struct {
		weapon   string
		distance float32
		weak     bool
		want     int
	}{
		{"PISTOL", 15, false, 20}, {"PISTOL", 22.5, false, 15}, {"PISTOL", 30, false, 10}, {"PISTOL", 45, false, 10},
		{"ASSAULT_RIFLE", 30, false, 14}, {"ASSAULT_RIFLE", 45, false, 11}, {"ASSAULT_RIFLE", 60, false, 7},
		{"SNIPER_RIFLE", 80, false, 120}, {"SNIPER_RIFLE", 120, false, 90}, {"SNIPER_RIFLE", 240, false, 60},
		{"PISTOL", 15, true, 40}, {"PISTOL", 22.5, true, 30}, {"ASSAULT_RIFLE", 45, true, 21}, {"SNIPER_RIFLE", 160, true, 120},
		{"PISTOL", 18.75, false, 18}, // 17,5 arrondi au plus proche, la demie vers le haut
	}
	for _, tc := range cases {
		if got := shotDamage(cfg.Weapons, cfg.Weapons.Weapons[tc.weapon], tc.distance, tc.weak); got != tc.want {
			t.Errorf("%s à %v m (point faible %v) = %d, attendu %d", tc.weapon, tc.distance, tc.weak, got, tc.want)
		}
	}
}

func TestArsenalCadenceAndAmmo(t *testing.T) {
	cfg := loadBalance(t)
	start := time.Date(2026, 12, 2, 12, 0, 0, 0, time.UTC)
	at := func(ms int) time.Time { return start.Add(time.Duration(ms) * time.Millisecond) }
	a := newArsenal(cfg.Weapons, []string{"PISTOL"})

	if got := a.fire("SNIPER_RIFLE", at(0)); got != ErrWeaponLocked {
		t.Errorf("arme verrouillée : %q", got)
	}
	// Pistolet, 3 tirs/s : un tir arrivé trop tôt est refusé, sans être décompté.
	if a.fire("PISTOL", at(0)) != "" || a.fire("PISTOL", at(10)) != ErrFireRate {
		t.Fatal("le deuxième tir à 10 ms aurait dû être refusé pour la cadence")
	}
	// La tolérance réseau admet des tirs groupés à l'arrivée, pas une cadence soutenue plus haute.
	if a.fire("PISTOL", at(120)) != "" {
		t.Error("tir à 120 ms : la tolérance réseau devait l'admettre")
	}
	for i := 2; i < 12; i++ {
		if got := a.fire("PISTOL", at(120+i*334)); got != "" {
			t.Fatalf("tir %d : %q", i+1, got)
		}
	}
	// Chargeur de 12 vide : il faut la pause du rechargement (1,2 s moins la tolérance).
	if got := a.fire("PISTOL", at(120+12*334)); got != ErrNoAmmo {
		t.Errorf("13e tir sans pause : %q, attendu %q", got, ErrNoAmmo)
	}
	if got := a.fire("PISTOL", at(120+11*334+900)); got != "" {
		t.Errorf("tir après le rechargement : %q", got)
	}

	// Fusil d'assaut débloqué : chargeur plein, réserve vide.
	a.unlock([]string{"ASSAULT_RIFLE"})
	ms := 0
	for i := 0; i < 30; i++ {
		ms += 112
		if got := a.fire("ASSAULT_RIFLE", at(ms)); got != "" {
			t.Fatalf("balle %d : %q", i+1, got)
		}
	}
	if got := a.fire("ASSAULT_RIFLE", at(ms+5000)); got != ErrNoAmmo || a.reserveFraction("ASSAULT_RIFLE") != 0 {
		t.Errorf("31e balle sans réserve : %q", got)
	}
	if !a.addAmmoCrate() || a.reserveFraction("ASSAULT_RIFLE") != 60.0/180 {
		t.Errorf("caisse de munitions : réserve %v", a.reserveFraction("ASSAULT_RIFLE"))
	}
	if got := a.fire("ASSAULT_RIFLE", at(ms+10000)); got != "" || a.guns["ASSAULT_RIFLE"].reserve != 30 {
		t.Errorf("après la caisse : %q, réserve %d", got, a.guns["ASSAULT_RIFLE"].reserve)
	}
}

func TestArsenalLoan(t *testing.T) {
	cfg := loadBalance(t)
	a := newArsenal(cfg.Weapons, []string{"PISTOL"})
	if a.loan("PISTOL", 10) {
		t.Error("une arme débloquée ne se prête pas")
	}
	if !a.loan("SNIPER_RIFLE", 10) || a.guns["SNIPER_RIFLE"].magazine != 5 || a.guns["SNIPER_RIFLE"].reserve != 5 {
		t.Fatalf("prêt : %+v", a.guns["SNIPER_RIFLE"])
	}
	if got := a.loaned(); len(got) != 1 || got[0] != "SNIPER_RIFLE" {
		t.Errorf("armes prêtées = %v", got)
	}
	a.onDeath()
	if a.guns["SNIPER_RIFLE"] != nil || a.guns["PISTOL"] == nil || a.reserveFraction("SNIPER_RIFLE") != 1 {
		t.Error("à la mort, seule l'arme prêtée est retirée")
	}
	a.loan("ASSAULT_RIFLE", 60)
	a.unlock([]string{"ASSAULT_RIFLE"})
	if a.onDeath(); a.guns["ASSAULT_RIFLE"] == nil {
		t.Error("une arme prêtée puis débloquée reste après la mort")
	}
}
