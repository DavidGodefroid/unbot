package squad

import (
	"math"
	"slices"
	"time"

	"github.com/davidgodefroid/unbot/server/gen/matchpb"
	"github.com/davidgodefroid/unbot/server/internal/encounter"
	"github.com/davidgodefroid/unbot/server/internal/spawn"
)

// robotShotTTL borne l'attente du DamageReport d'un tir de robot : passé ce délai, le tir
// est compté comme bloqué.
const robotShotTTL = 5 * time.Second

// Délais de l'ADR 0008, point 4 : tolérances réseau, pas des réglages de jeu.
const (
	placementTimeout  = 10 * time.Second // robot que l'hôte n'a pas placé : retiré du groupe
	hostReportTimeout = 20 * time.Second // aucun PlacementReport de l'hôte en SCANNING : migration
	hostRobotsTimeout = 20 * time.Second // aucun robot reçu de l'hôte en ENCOUNTER : migration
)

type robot struct {
	id        uint32
	kind      string
	health    int
	placedAt  time.Time // zéro : pas encore placé par l'hôte
	pos       *matchpb.Vec3
	destroyed bool
	pose      *matchpb.CompactRobotPose // dernière pose, relayée dans ServerFrame
	hostPose  *matchpb.CompactRobotPose // dernière pose reçue de l'hôte : base de ses variations
	// Cadence des tirs (robotMayFire) : début et balles de la rafale en cours, dernier tir.
	burstStart, lastShot time.Time
	burstShots           int
	// firedSeat : siège visé par le dernier tir accepté de r que l'hôte n'a pas encore suivi
	// d'une pose de r ; 0 : aucun. Voir lastSnapshot.
	firedSeat uint32
}

type pickup struct {
	msg      *matchpb.Pickup
	placedAt time.Time // zéro : pas encore placé
}

// shotKey désigne un tir de robot en attente : shot_seq ne numérote les tirs que chez
// l'hôte qui les émet (un nouvel hôte repart de 1), d'où l'hôte dans la clé.
type shotKey struct {
	host       string
	robot, seq uint32
}

type robotShot struct {
	target string
	muzzle *matchpb.Vec3
	at     time.Time
	order  uint64 // rang d'acceptation : le plus petit est le plus ancien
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
	shots      map[shotKey]robotShot
	shotOrder  uint64 // tirs de robots acceptés depuis le début du groupe
	log        *waveLog
	phaseEnds  time.Time
	lastDowned time.Time
	lastMedkit time.Time
	// phaseStarted : entrée en SCANNING ou en ENCOUNTER (délais de l'ADR 0008, point 4).
	phaseStarted time.Time
	withdrawn    bool // robots non placés déjà retirés
	drawnThreat  int  // menace avec laquelle le groupe a été tiré, 0 avant le tirage
}

func newEncounterState() *encounterState {
	return &encounterState{robots: map[uint32]*robot{}, pickups: map[uint32]*pickup{}, shots: map[shotKey]robotShot{}}
}

func (s *Squad) waveState(now time.Time) *matchpb.WaveState {
	// ADR 0014, point 2 : menace du tirage ; avant lui, celle qui servira.
	threat := s.drawnThreat
	if threat == 0 {
		threat = int(s.threat.Load())
	}
	state := &matchpb.WaveState{Phase: s.phase, Wave: s.wave, ThreatLevel: uint32(threat)} //nolint:gosec // 1 à 5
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

// stepPhase enchaîne les phases de l'annexe D et de l'ADR 0008 : LOBBY, puis SCANNING dès
// que l'escouade compte assez de joueurs connectés ; ENCOUNTER sur le PlacementReport de
// l'hôte, l'hôte passant au membre connecté suivant s'il se tait 20 s ; robots non placés
// retirés 10 s après l'entrée en ENCOUNTER ; en ENCOUNTER, l'hôte passe aussi au suivant
// s'il n'envoie aucun robot pendant 20 s ; INTERMISSION au dernier robot placé détruit ;
// SCANNING à la fin de l'entracte.
func (s *Squad) stepPhase(now time.Time) {
	switch s.phase {
	case matchpb.MatchPhase_LOBBY:
		if s.connected() >= s.deps.Config.Player.Squad.MinPlayers {
			s.enterScanning(now)
		}
	case matchpb.MatchPhase_SCANNING:
		if now.Sub(s.phaseStarted) >= hostReportTimeout {
			s.phaseStarted = now
			s.passHost(now)
		}
	case matchpb.MatchPhase_ENCOUNTER:
		if now.Sub(s.hostHeard) >= hostRobotsTimeout {
			s.hostHeard = now // seul connecté : il reste hôte, le délai repart
			s.passHost(now)
		}
		if !s.withdrawn && now.Sub(s.phaseStarted) >= placementTimeout {
			s.withdrawUnplaced(now)
		}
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

// withdrawUnplaced retire du groupe les robots que l'hôte n'a pas placés : ils ne comptent
// ni comme détruits ni comme restants et ne rapportent rien (ADR 0008, point 4).
func (s *Squad) withdrawUnplaced(now time.Time) {
	s.withdrawn = true
	for id, r := range s.robots {
		if r.placedAt.IsZero() {
			delete(s.robots, id)
		}
	}
	if s.log == nil || len(s.robots) == len(s.log.composition.Robots) {
		return
	}
	s.log.composition.Robots = slices.DeleteFunc(slices.Clone(s.log.composition.Robots), func(r spawn.Robot) bool {
		return s.robots[uint32(r.RobotID)] == nil //nolint:gosec // 12 robots au plus
	})
	s.broadcast(matchpb.OpCode_OP_CODE_WAVE_STATE, s.waveState(now))
}

func (s *Squad) enterScanning(now time.Time) {
	s.phase, s.wave = matchpb.MatchPhase_SCANNING, s.wave+1
	s.encounterState = newEncounterState()
	s.phaseStarted = now
	for _, m := range s.members { // nouveaux robots, mêmes identifiants : poses absolues d'abord
		m.sentRobots = map[uint32]*matchpb.CompactRobotPose{}
	}
	s.broadcast(matchpb.OpCode_OP_CODE_WAVE_STATE, s.waveState(now))
	// La menace change toutes les 30 min : relue hors de la boucle, prête pour la composition.
	go func() { s.threat.Store(int64(s.deps.Threat(s.cell))) }()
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
	seed, threat := s.deps.Random()&math.MaxInt64, int(s.threat.Load())
	group, err := spawn.Generate(s.deps.Config, seed, area, threat, level, groups, max(1, players), s.deps.Table.UnlockedWeapons(level))
	if err != nil {
		return err
	}
	s.log = &waveLog{seed: seed, composition: encounter.Composition{Robots: group.Robots, Pickups: group.Pickups},
		started: now, events: s.pending}
	s.pending, s.drawnThreat = map[string][]encounter.SquadEvent{}, threat
	for _, r := range group.Robots {
		id := uint32(r.RobotID) //nolint:gosec // 12 robots au plus
		s.robots[id] = &robot{id: id, kind: r.Type, health: s.deps.Config.Robots.Robots[r.Type].Health}
	}
	for _, p := range group.Pickups {
		id := uint32(p.PickupID) //nolint:gosec // un objet par groupe
		s.pickups[id] = &pickup{msg: &matchpb.Pickup{PickupId: id, Type: matchpb.PickupType(matchpb.PickupType_value[p.Type]),
			Weapon: matchpb.WeaponId(matchpb.WeaponId_value[p.Weapon])}}
	}
	s.phase, s.phaseStarted, s.hostHeard = matchpb.MatchPhase_ENCOUNTER, now, now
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

// settle passe le groupe au règlement : chaque membre et chaque joueur qui y a marqué. Il
// rend le canal fermé à la fin du règlement, nil sans groupe à régler.
func (s *Squad) settle(now time.Time, destroyed bool) <-chan struct{} {
	if s.log == nil {
		return nil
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
	return s.deps.Settle(wave)
}

// Close règle le groupe en cours tel qu'il est : le match se ferme. Hors d'un groupe, les
// événements en attente (mort pendant l'entracte) sont réglés seuls, sous le rang du
// groupe qui aurait suivi. Il rend le canal fermé à la fin du règlement, nil sans
// règlement.
func (s *Squad) Close(now time.Time) <-chan struct{} {
	if s.log == nil && len(s.pending) > 0 {
		if s.phase == matchpb.MatchPhase_INTERMISSION {
			s.wave++
		}
		s.log = &waveLog{started: now, events: s.pending}
		s.pending = map[string][]encounter.SquadEvent{}
	}
	done := s.settle(now, false)
	for _, id := range s.order {
		s.deps.Left(s.id, id)
	}
	return done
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
