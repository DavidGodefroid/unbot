using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Transformation rigide entre deux repères alignés sur la gravité : rotation autour de Y
    /// puis translation (annexe E, « Calcul de la colocalisation » : on ne garde de T que la
    /// translation et le lacet). <c>Apply(p) = R(lacet) · p + translation</c>.
    /// </summary>
    public readonly struct SquadTransform : IEquatable<SquadTransform>
    {
        public SquadTransform(float yaw, Vector3 translation)
        {
            Yaw = yaw;
            Translation = translation;
        }

        public static SquadTransform Identity => default;

        /// <summary>Rotation autour de Y, en radians, même sens que <c>RobotPoseData.Yaw</c>.</summary>
        public float Yaw { get; }

        public Vector3 Translation { get; }

        public Quaternion Rotation => Interpolation.FromYaw(Yaw);

        public static bool operator ==(SquadTransform left, SquadTransform right) => left.Equals(right);

        public static bool operator !=(SquadTransform left, SquadTransform right) => !left.Equals(right);

        public Vector3 Apply(Vector3 point) => Vector3.Transform(point, Rotation) + Translation;

        /// <summary>Une direction ne subit que la rotation.</summary>
        public Vector3 ApplyDirection(Vector3 direction) => Vector3.Transform(direction, Rotation);

        public Quaternion Apply(Quaternion rotation) => Quaternion.Normalize(Rotation * rotation);

        public float ApplyYaw(float yaw) => Interpolation.ToYaw(Interpolation.FromYaw(yaw + Yaw));

        public Pose Apply(Pose pose) => new Pose(Apply(pose.Position), Apply(pose.Rotation));

        /// <summary><c>this.Then(next).Apply(p) == next.Apply(this.Apply(p))</c>.</summary>
        public SquadTransform Then(SquadTransform next) =>
            new SquadTransform(Interpolation.ToYaw(Interpolation.FromYaw(Yaw + next.Yaw)), next.Apply(Translation));

        public SquadTransform Inverse()
        {
            Quaternion back = Interpolation.FromYaw(-Yaw);
            return new SquadTransform(-Yaw, -Vector3.Transform(Translation, back));
        }

        public bool Equals(SquadTransform other) => Yaw.Equals(other.Yaw) && Translation.Equals(other.Translation);

        public override bool Equals(object obj) => obj is SquadTransform other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Yaw, Translation);
    }

    /// <summary>
    /// Transformation courante du repère local vers celui de l'escouade (celui de l'hôte).
    /// Calculée par la colocalisation QR (lot #22), qui implémentera cette interface ; ici,
    /// <see cref="IdentitySquadFrame"/> (hôte, solo) et <see cref="FixedSquadFrame"/>.
    /// </summary>
    public interface ISquadFrame
    {
        ColocalizationState State { get; }

        /// <summary>Du repère local vers celui de l'escouade.</summary>
        SquadTransform LocalToSquad { get; }

        /// <summary>Augmente à chaque nouvelle transformation (resynchronisation).</summary>
        int Version { get; }

        /// <summary>Levé après chaque changement de transformation.</summary>
        event Action<ISquadFrame> Changed;
    }

    /// <summary>Le repère local EST celui de l'escouade : l'hôte, et le jeu solo.</summary>
    public sealed class IdentitySquadFrame : ISquadFrame
    {
        public event Action<ISquadFrame> Changed
        {
            add { }
            remove { }
        }

        public ColocalizationState State => ColocalizationState.Aligned;

        public SquadTransform LocalToSquad => SquadTransform.Identity;

        public int Version => 1;
    }

    /// <summary>Transformation posée à la main : tests, et en attendant le lot #22.</summary>
    public sealed class FixedSquadFrame : ISquadFrame
    {
        public event Action<ISquadFrame> Changed;

        public ColocalizationState State { get; private set; } = ColocalizationState.NotAligned;

        public SquadTransform LocalToSquad { get; private set; }

        public int Version { get; private set; }

        public void Set(SquadTransform localToSquad)
        {
            LocalToSquad = localToSquad;
            State = ColocalizationState.Aligned;
            Version++;
            Changed?.Invoke(this);
        }
    }

    /// <summary><see cref="IColocalizationProvider"/> de Game.Core sur un <see cref="ISquadFrame"/>.</summary>
    public sealed class SquadFrameColocalization : IColocalizationProvider
    {
        private readonly ISquadFrame _frame;

        public SquadFrameColocalization(ISquadFrame frame)
        {
            _frame = frame ?? throw new ArgumentNullException(nameof(frame));
        }

        public ColocalizationState State => _frame.State;

        public Vector3 LocalToSquad(Vector3 localPosition) => _frame.LocalToSquad.Apply(localPosition);

        public Vector3 SquadToLocal(Vector3 squadPosition) => _frame.LocalToSquad.Inverse().Apply(squadPosition);

        public Pose LocalToSquad(Pose localPose) => _frame.LocalToSquad.Apply(localPose);

        public Pose SquadToLocal(Pose squadPose) => _frame.LocalToSquad.Inverse().Apply(squadPose);
    }

    /// <summary>
    /// Conversion des messages : tout ce qui part est dans le repère de l'escouade, tout ce qui
    /// est rendu dans le repère local (annexe E). Les vues interpolées restent dans le repère de
    /// l'escouade et ne sont converties qu'au rendu, avec la transformation du moment : une
    /// resynchronisation s'applique d'un coup à tout le tampon.
    /// </summary>
    public static class SquadFrames
    {
        /// <summary>Pose du joueur vers le repère de l'escouade ; tous les champs suivent (couverture, siège).</summary>
        public static PlayerStateMessage ToSquad(PlayerStateMessage local, SquadTransform localToSquad) =>
            Transform(local ?? throw new ArgumentNullException(nameof(local)), localToSquad);

        /// <summary>Pose d'un coéquipier reçue, vers le repère local : l'inverse de <see cref="ToSquad(PlayerStateMessage, SquadTransform)"/>.</summary>
        public static PlayerStateMessage ToLocal(PlayerStateMessage squad, SquadTransform squadToLocal) =>
            Transform(squad ?? throw new ArgumentNullException(nameof(squad)), squadToLocal);

        /// <summary>
        /// Copie transformée. La pose compacte (ADR 0010), quand elle est là, est celle que le
        /// transport envoie : elle est transformée aussi, au centimètre et au centième de degré
        /// près ; le tangage ne change pas, la transformation n'étant qu'un lacet.
        /// </summary>
        private static PlayerStateMessage Transform(PlayerStateMessage m, SquadTransform t) => new PlayerStateMessage
        {
            Tick = m.Tick, Position = t.Apply(m.Position), Rotation = t.Apply(m.Rotation), Weapon = m.Weapon, Status = m.Status,
            InCover = m.InCover, Seat = m.Seat, PitchCdeg = m.PitchCdeg,
            PositionCm = m.PositionCm == null ? null : Compact.ToCompact(t.Apply(Compact.ToMeters(m.PositionCm))),
            YawCdeg = m.PositionCm == null ? m.YawCdeg : Compact.ToCentidegrees(Compact.FromCentidegrees(m.YawCdeg) + t.Yaw),
        };

        public static ShotClaimMessage ToSquad(ShotClaimMessage local, SquadTransform localToSquad)
        {
            if (local == null)
            {
                throw new ArgumentNullException(nameof(local));
            }

            return new ShotClaimMessage
            {
                ShotSeq = local.ShotSeq, Weapon = local.Weapon, RobotId = local.RobotId, WeakPoint = local.WeakPoint, Distance = local.Distance,
                Origin = localToSquad.Apply(local.Origin), Direction = localToSquad.ApplyDirection(local.Direction),
            };
        }

        /// <summary>Tir d'un robot reçu de l'hôte : la bouche du canon, dans le repère local.</summary>
        public static RobotFireIntentMessage ToLocal(RobotFireIntentMessage squad, SquadTransform squadToLocal)
        {
            if (squad == null)
            {
                throw new ArgumentNullException(nameof(squad));
            }

            return new RobotFireIntentMessage
            {
                RobotId = squad.RobotId, TargetUserId = squad.TargetUserId, ShotSeq = squad.ShotSeq, Muzzle = squadToLocal.Apply(squad.Muzzle), TargetSeat = squad.TargetSeat,
            };
        }

        /// <summary>État du groupe reçu : les objets à ramasser, dans le repère local. Le reste est repris tel quel.</summary>
        public static WaveStateMessage ToLocal(WaveStateMessage squad, SquadTransform squadToLocal)
        {
            if (squad == null)
            {
                throw new ArgumentNullException(nameof(squad));
            }

            var pickups = new PickupData[squad.Pickups.Count];
            for (int i = 0; i < pickups.Length; i++)
            {
                PickupData p = squad.Pickups[i];
                pickups[i] = new PickupData { PickupId = p.PickupId, Type = p.Type, Weapon = p.Weapon, Position = squadToLocal.Apply(p.Position) };
            }

            return new WaveStateMessage
            {
                Phase = squad.Phase, Wave = squad.Wave, Seed = squad.Seed, Spawns = squad.Spawns, Pickups = pickups, NextWaveInMs = squad.NextWaveInMs,
                ThreatLevel = squad.ThreatLevel,
            };
        }

        public static RobotView ToLocal(RobotView squad, SquadTransform squadToLocal) =>
            new RobotView(squad.Data, squadToLocal.Apply(squad.Position), squadToLocal.ApplyYaw(squad.Yaw), squad.Extrapolated);

        /// <summary>
        /// Vue d'un coéquipier vers le repère local : la pose interpolée ET le dernier état reçu
        /// (position, rotation, pose compacte), pour qu'aucun champ rendu ne reste dans le repère
        /// de l'escouade.
        /// </summary>
        public static TeammateView ToLocal(TeammateView squad, SquadTransform squadToLocal) =>
            new TeammateView(
                squad.State == null ? null : ToLocal(squad.State, squadToLocal),
                squadToLocal.Apply(squad.Position), squadToLocal.Apply(squad.Rotation), squad.Extrapolated);
    }
}
