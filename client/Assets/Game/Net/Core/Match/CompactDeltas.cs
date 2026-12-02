using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Pose compacte des joueurs et variations des robots et des coéquipiers (ADR 0010, points 4 et 6).
    /// Tout se calcule sur les entiers déjà arrondis : appliquer à une pose la variation calculée
    /// depuis elle redonne exactement la pose suivante, sans dérive. Le lacet n'est pas replié à ±180°
    /// dans une variation : la somme reste exacte même si l'émetteur ne replie pas.
    /// </summary>
    public static partial class Compact
    {
        public static CompactVec3Data ToCompact(Vector3 meters) =>
            new CompactVec3Data { XCm = ToCentimeters(meters.X), YCm = ToCentimeters(meters.Y), ZCm = ToCentimeters(meters.Z) };

        public static Vector3 ToMeters(CompactVec3Data cm) =>
            cm == null ? Vector3.Zero : new Vector3(cm.XCm / CentimetersPerMeter, cm.YCm / CentimetersPerMeter, cm.ZCm / CentimetersPerMeter);

        /// <summary>
        /// Lacet (autour de Y) et tangage (autour de X, positif vers le bas comme
        /// <see cref="Quaternion.CreateFromYawPitchRoll"/>) d'une rotation, en centièmes de degré ; le
        /// roulis est perdu. Le regard vers l'avant (+Z) tourné par la rotation donne les deux angles.
        /// </summary>
        public static (int YawCdeg, int PitchCdeg) YawPitch(Quaternion rotation)
        {
            Quaternion q = rotation == default ? Quaternion.Identity : Quaternion.Normalize(rotation);
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, q);
            float yaw = (float)Math.Atan2(forward.X, forward.Z);
            float pitch = (float)Math.Asin(Math.Max(-1f, Math.Min(1f, -forward.Y)));
            return (ToCentidegrees(yaw), ToCentidegrees(pitch));
        }

        /// <summary>Rotation d'un lacet et d'un tangage en centièmes de degré, sans roulis.</summary>
        public static Quaternion Rotation(int yawCdeg, int pitchCdeg) =>
            Quaternion.CreateFromYawPitchRoll(FromCentidegrees(yawCdeg), FromCentidegrees(pitchCdeg), 0f);

        public static CompactRobotPoseData Copy(CompactRobotPoseData r) => new CompactRobotPoseData
        {
            RobotId = r.RobotId, XCm = r.XCm, YCm = r.YCm, ZCm = r.ZCm, YawCdeg = r.YawCdeg, State = r.State, TargetSeat = r.TargetSeat, AimProgress = r.AimProgress,
        };

        /// <summary>Variation de <paramref name="from"/> à <paramref name="to"/>, null s'ils sont identiques.
        /// État, siège visé et visée ne sont présents que s'ils changent.</summary>
        public static RobotDeltaData Between(CompactRobotPoseData from, CompactRobotPoseData to)
        {
            var d = new RobotDeltaData
            {
                RobotId = to.RobotId,
                DxCm = unchecked(to.XCm - from.XCm),
                DyCm = unchecked(to.YCm - from.YCm),
                DzCm = unchecked(to.ZCm - from.ZCm),
                DyawCdeg = unchecked(to.YawCdeg - from.YawCdeg),
                State = to.State != from.State ? to.State : (RobotState?)null,
                TargetSeat = to.TargetSeat != from.TargetSeat ? to.TargetSeat : (uint?)null,
                AimProgress = to.AimProgress != from.AimProgress ? to.AimProgress : (uint?)null,
            };
            bool same = d.DxCm == 0 && d.DyCm == 0 && d.DzCm == 0 && d.DyawCdeg == 0 && d.State == null && d.TargetSeat == null && d.AimProgress == null;
            return same ? null : d;
        }

        /// <summary>Pose obtenue en appliquant <paramref name="d"/> à <paramref name="from"/> ; un champ facultatif absent est inchangé.</summary>
        public static CompactRobotPoseData Apply(CompactRobotPoseData from, RobotDeltaData d) => new CompactRobotPoseData
        {
            RobotId = from.RobotId,
            XCm = unchecked(from.XCm + d.DxCm),
            YCm = unchecked(from.YCm + d.DyCm),
            ZCm = unchecked(from.ZCm + d.DzCm),
            YawCdeg = unchecked(from.YawCdeg + d.DyawCdeg),
            State = d.State ?? from.State,
            TargetSeat = d.TargetSeat ?? from.TargetSeat,
            AimProgress = d.AimProgress ?? from.AimProgress,
        };
    }
}
