package squad

import (
	"github.com/davidgodefroid/unbot/server/gen/matchpb"
)

// Variations de l'ADR 0010 (point 6). Elles se calculent sur les valeurs entières déjà
// arrondies : rejouées par le client depuis la dernière pose reçue, elles redonnent
// exactement les poses envoyées.

// seatPose est la pose d'un siège telle qu'un joueur l'a reçue : base des variations.
type seatPose struct {
	compact    bool // pose compacte : une variation peut la suivre
	tick       uint32
	x, y, z    int32
	yaw, pitch int32
	weapon     matchpb.WeaponId
	status     matchpb.PlayerStatus
	cover      bool
}

func poseOfState(state *matchpb.PlayerState) *seatPose {
	p := state.GetPositionCm()
	return &seatPose{
		compact: p != nil, tick: state.GetTick(), x: p.GetXCm(), y: p.GetYCm(), z: p.GetZCm(),
		yaw: state.GetYawCdeg(), pitch: state.GetPitchCdeg(), weapon: state.GetWeapon(), status: state.GetStatus(), cover: state.GetInCover(),
	}
}

// addPlayer ajoute la pose de m à la trame de to : variation (PlayerDelta) depuis base, la
// dernière pose de ce siège envoyée à to ; pose absolue au premier envoi, si le tick recule
// (nouvelle connexion de m) ou si l'une des deux poses n'est pas compacte.
func addPlayer(frame *matchpb.ServerFrame, to, m *member, base *seatPose) {
	pose := poseOfState(m.state)
	to.sentSeats[m.seat] = pose
	if !pose.compact || base == nil || !base.compact || pose.tick < base.tick {
		frame.Players = append(frame.Players, m.state)
		return
	}
	delta := &matchpb.PlayerDelta{
		Seat: m.seat, Dtick: pose.tick - base.tick, DxCm: pose.x - base.x, DyCm: pose.y - base.y, DzCm: pose.z - base.z,
		DyawCdeg: pose.yaw - base.yaw, DpitchCdeg: pose.pitch - base.pitch,
	}
	if pose.weapon != base.weapon {
		delta.Weapon = &pose.weapon
	}
	if pose.status != base.status {
		delta.Status = &pose.status
	}
	if pose.cover != base.cover {
		delta.InCover = &pose.cover
	}
	frame.PlayerDeltas = append(frame.PlayerDeltas, delta)
}
