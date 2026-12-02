package squad

import (
	"math"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/balance"
)

// lifeEpsilon est la tolérance numérique de PlayerHealth sur les sommes de pas : pas un réglage.
const lifeEpsilon = 1e-4

// lifeEvent est un changement d'état signalé par life (PlayerLifeEvent de Game.Core).
type lifeEvent int

const (
	eventDowned lifeEvent = iota
	eventRevived
	eventDied
	eventRecovered
)

// life est la vie d'un joueur d'escouade, tenue par le serveur : portage de PlayerHealth
// (core/Runtime/Player, règles de son README) en escouade. Vie à zéro : à terre ; relève
// par un coéquipier à moins du rayon pendant le temps de maintien ; sans relève, mort,
// puis récupération et retour en vie pleine.
//
// Le serveur ne sait pas si le joueur est à couvert : la régénération est admise dès que le
// délai sans dégât est écoulé, comme si le joueur l'était (PlayerState ne porte pas
// l'information). La vie du serveur peut donc dépasser celle du téléphone, jamais l'inverse.
type life struct {
	cfg            balance.Player
	health         float64
	sinceDamage    float64
	timer          float64
	reviveProgress float64
	status         matchpb.PlayerStatus // ALIVE, DOWNED ou RECOVERING
	paused         bool
}

func newLife(cfg balance.Player) *life {
	return &life{cfg: cfg, health: float64(cfg.MaxHealth), status: matchpb.PlayerStatus_ALIVE}
}

// canPlay est vrai en vie et hors pause : seul cet état marque, subit et ramasse.
func (l *life) canPlay() bool { return l.status == matchpb.PlayerStatus_ALIVE && !l.paused }

// shownStatus est l'état publié : PAUSED pour un joueur en vie en pause.
func (l *life) shownStatus() matchpb.PlayerStatus {
	if l.canPlay() || l.status != matchpb.PlayerStatus_ALIVE {
		return l.status
	}
	return matchpb.PlayerStatus_PAUSED
}

// points est la vie entière publiée (PlayerHealth.HealthPoints).
func (l *life) points() int32 {
	if l.health <= 0 {
		return 0
	}
	return max(1, int32(math.Floor(l.health+lifeEpsilon)))
}

// damage applique des dégâts ; vrai si le joueur vient d'être mis à terre.
func (l *life) damage(amount int) bool {
	if amount <= 0 || !l.canPlay() {
		return false
	}
	l.sinceDamage = 0
	l.health -= float64(amount)
	if l.health > 0 {
		return false
	}
	l.health, l.status, l.timer, l.reviveProgress = 0, matchpb.PlayerStatus_DOWNED, l.cfg.DownedDurationS, 0
	return true
}

// heal rend fraction de la vie maximale ; faux si la trousse n'est pas consommée (hors
// jeu, ou vie pleine).
func (l *life) heal(fraction float64) bool {
	maxHealth := float64(l.cfg.MaxHealth)
	if !l.canPlay() || l.health >= maxHealth {
		return false
	}
	l.health = math.Min(maxHealth, l.health+fraction*maxHealth)
	return true
}

// tick avance de dt secondes. nearest est la distance du coéquipier en jeu le plus proche
// (+Inf sans coéquipier). La relève est jugée avant les minuteries : si le maintien aboutit
// au pas même où le temps à terre expire, le joueur est relevé.
func (l *life) tick(dt, nearest float64) []lifeEvent {
	var events []lifeEvent
	if l.status == matchpb.PlayerStatus_DOWNED {
		if nearest < l.cfg.Revive.RadiusM {
			l.reviveProgress += dt
		} else {
			l.reviveProgress = 0
		}
		if l.reviveProgress >= l.cfg.Revive.HoldS-lifeEpsilon {
			l.status, l.health, l.sinceDamage, l.reviveProgress = matchpb.PlayerStatus_ALIVE, float64(l.cfg.Revive.Health), 0, 0
			events = append(events, eventRevived)
		}
	}
	remaining := dt
	for l.status != matchpb.PlayerStatus_ALIVE {
		if l.timer-remaining > lifeEpsilon {
			l.timer -= remaining
			return events
		}
		remaining = math.Max(0, remaining-l.timer)
		if l.status == matchpb.PlayerStatus_DOWNED {
			l.status, l.timer, l.reviveProgress = matchpb.PlayerStatus_RECOVERING, l.cfg.SoloRecoveryS, 0
			events = append(events, eventDied)
		} else {
			l.status, l.health, l.sinceDamage = matchpb.PlayerStatus_ALIVE, float64(l.cfg.MaxHealth), 0
			events = append(events, eventRecovered)
		}
	}
	if !l.paused {
		l.regenerate(remaining)
	}
	return events
}

func (l *life) regenerate(dt float64) {
	before := l.sinceDamage
	l.sinceDamage += dt
	regenCap := float64(l.cfg.Regen.Cap)
	if l.health >= regenCap {
		return
	}
	if active := l.sinceDamage - math.Max(before, l.cfg.Regen.DelayS); active > 0 {
		l.health = math.Min(regenCap, l.health+l.cfg.Regen.RatePerS*active)
	}
}

// remainingMs est le temps restant à terre ou en récupération, en millisecondes.
func (l *life) remainingMs() uint32 {
	if l.status == matchpb.PlayerStatus_ALIVE {
		return 0
	}
	return uint32(math.Max(0, math.Round(l.timer*1000)))
}
