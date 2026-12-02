package squad

import (
	"math"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// robotShotTTL borne l'attente du DamageReport d'un tir de robot : passé ce délai, le tir
// est compté comme bloqué.
const robotShotTTL = 5 * time.Second

type robot struct {
	id        uint32
	kind      string
	health    int
	placedAt  time.Time // zéro : pas encore placé par l'hôte
	pos       *matchpb.Vec3
	destroyed bool
}

type pickup struct {
	msg      *matchpb.Pickup
	placedAt time.Time // zéro : pas encore placé
}

type shotKey struct{ robot, seq uint32 }

type robotShot struct {
	target string
	muzzle *matchpb.Vec3
	at     time.Time
}

// waveLog garde ce qu'il faut pour régler un groupe : sa composition et, par joueur, ses
// événements dans l'ordre.
type waveLog struct {
	seed        uint64
	composition encounter.Composition
	started     time.Time
	events      map[string][]encounter.SquadEvent
}

// encounterState est l'état du groupe en cours.
type encounterState struct {
	robots     map[uint32]*robot
	pickups    map[uint32]*pickup
	snapshot   *matchpb.RobotSnapshot
	shots      map[shotKey]robotShot
	log        *waveLog
	phaseEnds  time.Time
	lastDowned time.Time
	lastMedkit time.Time
}

func newEncounterState() *encounterState {
	return &encounterState{robots: map[uint32]*robot{}, pickups: map[uint32]*pickup{}, shots: map[shotKey]robotShot{}}
}

func (s *Squad) waveState(now time.Time) *matchpb.WaveState {
	state := &matchpb.WaveState{Phase: s.phase, Wave: s.wave}
	if s.log != nil {
		state.Seed = s.log.seed
		for _, r := range s.log.composition.Robots {
			state.Spawns = append(state.Spawns, &matchpb.RobotSpawn{RobotId: uint32(r.RobotID), Type: matchpb.RobotType(matchpb.RobotType_value[r.Type])}) //nolint:gosec // 12 robots au plus
		}
	}
	for _, id := range sortedKeys(s.pickups) {
		state.Pickups = append(state.Pickups, s.pickups[id].msg)
	}
	if s.phase == matchpb.MatchPhase_INTERMISSION {
		state.NextWaveInMs = uint32(max(0, s.phaseEnds.Sub(now).Milliseconds())) //nolint:gosec // 40 s au plus
	}
	return state
}

// stepPhase enchaîne les phases de l'annexe D : LOBBY, puis SCANNING dès que l'escouade
// compte assez de joueurs connectés ; ENCOUNTER sur le PlacementReport de l'hôte ;
// INTERMISSION au dernier robot détruit ; SCANNING à la fin de l'entracte.
func (s *Squad) stepPhase(now time.Time) {
	switch s.phase {
	case matchpb.MatchPhase_LOBBY:
		if s.connected() >= s.deps.Config.Player.Squad.MinPlayers {
			s.enterScanning(now)
		}
	case matchpb.MatchPhase_ENCOUNTER:
		if s.log != nil && s.allDestroyed() {
			s.endWave(now)
		}
	case matchpb.MatchPhase_INTERMISSION:
		if !now.Before(s.phaseEnds) {
			s.enterScanning(now)
		}
	}
	changed := false
	for id, p := range s.pickups {
		if !p.placedAt.IsZero() && now.Sub(p.placedAt).Seconds() >= s.deps.Config.Pickups.DespawnS {
			delete(s.pickups, id)
			changed = true
		}
	}
	if changed {
		s.broadcast(matchpb.OpCode_OP_CODE_WAVE_STATE, s.waveState(now))
	}
	for key, shot := range s.shots {
		if now.Sub(shot.at) >= robotShotTTL {
			delete(s.shots, key)
		}
	}
}

func (s *Squad) allDestroyed() bool {
	for _, r := range s.robots {
		if !r.destroyed {
			return false
		}
	}
	return true
}

func (s *Squad) enterScanning(now time.Time) {
	s.phase, s.wave = matchpb.MatchPhase_SCANNING, s.wave+1
	s.encounterState = newEncounterState()
	s.broadcast(matchpb.OpCode_OP_CODE_WAVE_STATE, s.waveState(now))
}

// compose tire le groupe avec la fonction du solo (spawn.Generate) : niveau du joueur
// connecté le plus avancé, groupes détruits de la série la plus courte, budget pour le
// nombre de joueurs connectés.
func (s *Squad) compose(area float32, now time.Time) error {
	level, groups, players := 1, math.MaxInt, 0
	for _, m := range s.members {
		if m.connected && m.life != nil {
			level, groups, players = max(level, s.level(m)), min(groups, m.streak.Groups), players+1
		}
	}
	if players == 0 {
		groups = 0
	}
	seed := s.deps.Random() & math.MaxInt64
	group, err := spawn.Generate(s.deps.Config, seed, area, s.deps.Threat(s.cell), level, groups, max(1, players), s.deps.Table.UnlockedWeapons(level))
	if err != nil {
		return err
	}
	s.log = &waveLog{seed: seed, composition: encounter.Composition{Robots: group.Robots, Pickups: group.Pickups},
		started: now, events: s.pending}
	s.pending = map[string][]encounter.SquadEvent{}
	for _, r := range group.Robots {
		id := uint32(r.RobotID) //nolint:gosec // 12 robots au plus
		s.robots[id] = &robot{id: id, kind: r.Type, health: s.deps.Config.Robots.Robots[r.Type].Health}
	}
	for _, p := range group.Pickups {
		id := uint32(p.PickupID) //nolint:gosec // un objet par groupe
		s.pickups[id] = &pickup{msg: &matchpb.Pickup{PickupId: id, Type: matchpb.PickupType(matchpb.PickupType_value[p.Type]),
			Weapon: matchpb.WeaponId(matchpb.WeaponId_value[p.Weapon])}}
	}
	s.phase = matchpb.MatchPhase_ENCOUNTER
	s.broadcast(matchpb.OpCode_OP_CODE_WAVE_STATE, s.waveState(now))
	return nil
}

// endWave règle le groupe détruit et ouvre l'entracte (spawn.json, next_group_delay_s).
func (s *Squad) endWave(now time.Time) {
	s.settle(now, len(s.robots) > 0)
	delay := s.deps.Config.Spawn.NextGroupDelayS
	fraction := float64(s.deps.Random()>>11) / (1 << 53)
	s.phase = matchpb.MatchPhase_INTERMISSION
	s.phaseEnds = now.Add(time.Duration((delay.Min + fraction*(delay.Max-delay.Min)) * float64(time.Second)))
	s.broadcast(matchpb.OpCode_OP_CODE_WAVE_STATE, s.waveState(now))
}

// settle passe le groupe au règlement : chaque membre et chaque joueur qui y a marqué.
func (s *Squad) settle(now time.Time, destroyed bool) {
	if s.log == nil {
		return
	}
	wave := encounter.SquadWave{
		MatchID: s.id, Wave: int(s.wave), Seed: s.log.seed, Cell: s.cell, Composition: s.log.composition,
		StartedAt: s.log.started, EndedAt: now, Destroyed: destroyed,
	}
	seen := map[string]bool{}
	var ids []string
	for _, id := range s.order {
		if s.members[id].life != nil && len(s.log.composition.Robots) > 0 { // connecté au moins une fois
			ids = append(ids, id)
		}
	}
	for _, id := range append(ids, sortedKeys(s.log.events)...) {
		if !seen[id] {
			seen[id] = true
			wave.Players = append(wave.Players, encounter.SquadPlayer{UserID: id, Events: s.log.events[id]})
		}
	}
	s.log = nil
	s.deps.Settle(wave)
}

// Close règle le groupe en cours tel qu'il est : le match se ferme. Hors d'un groupe, les
// événements en attente (mort pendant l'entracte) sont réglés seuls, sous le rang du
// groupe qui aurait suivi.
func (s *Squad) Close(now time.Time) {
	if s.log == nil && len(s.pending) > 0 {
		if s.phase == matchpb.MatchPhase_INTERMISSION {
			s.wave++
		}
		s.log = &waveLog{started: now, events: s.pending}
		s.pending = map[string][]encounter.SquadEvent{}
	}
	s.settle(now, false)
}

// record note un événement dans le groupe en cours ; hors d'un groupe, il attend le suivant.
func (s *Squad) record(userID string, event encounter.SquadEvent) {
	if s.log != nil {
		s.log.events[userID] = append(s.log.events[userID], event)
	} else {
		s.pending[userID] = append(s.pending[userID], event)
	}
}

func (s *Squad) dropShotsAt(userID string) {
	for key, shot := range s.shots {
		if shot.target == userID {
			delete(s.shots, key)
		}
	}
}
