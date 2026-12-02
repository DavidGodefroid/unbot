using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>Unités des formes compactes de l'ADR 0008 : les types sont ceux du contrat
    /// (<see cref="CompactRobotPoseData"/>), ces fonctions convertissent vers et depuis les unités du jeu.</summary>
    public static partial class Compact
    {
        public const float CentimetersPerMeter = 100f;

        public const int CentidegreesPerHalfTurn = 18000;

        public const int AimSteps = 255;

        /// <summary>Mètres vers centimètres entiers, arrondis ; borné à ±200 km (2·10^7 cm), 0 pour un réel non fini.</summary>
        public static int ToCentimeters(float meters)
        {
            if (float.IsNaN(meters) || float.IsInfinity(meters))
            {
                return 0;
            }

            return (int)Math.Round(Math.Max(-2e7, Math.Min(2e7, meters * (double)CentimetersPerMeter)));
        }

        /// <summary>Radians vers centièmes de degré dans ]−18000, 18000].</summary>
        public static int ToCentidegrees(float yaw)
        {
            if (float.IsNaN(yaw) || float.IsInfinity(yaw))
            {
                return 0;
            }

            double c = Math.Round(yaw * CentidegreesPerHalfTurn / Math.PI) % (2 * CentidegreesPerHalfTurn);
            if (c > CentidegreesPerHalfTurn)
            {
                c -= 2 * CentidegreesPerHalfTurn;
            }
            else if (c <= -CentidegreesPerHalfTurn)
            {
                c += 2 * CentidegreesPerHalfTurn;
            }

            return (int)c;
        }

        public static float FromCentidegrees(int centidegrees) => (float)(centidegrees * Math.PI / CentidegreesPerHalfTurn);

        /// <summary>Progression 0–1 vers 0–255, bornée.</summary>
        public static uint ToAimByte(float progress) =>
            float.IsNaN(progress) ? 0u : (uint)Math.Round(Math.Max(0f, Math.Min(1f, progress)) * AimSteps);

        /// <summary>0–255 vers 0–1 ; une valeur au-delà de 255 vaut 1.</summary>
        public static float FromAimByte(uint aim) => Math.Min(aim, (uint)AimSteps) / (float)AimSteps;

        /// <summary>Position d'un robot compact, en mètres.</summary>
        public static Vector3 Position(CompactRobotPoseData robot) =>
            new Vector3(robot.XCm / CentimetersPerMeter, robot.YCm / CentimetersPerMeter, robot.ZCm / CentimetersPerMeter);

        /// <summary>Forme compacte d'une pose de robot, avec le siège visé <paramref name="targetSeat"/>.</summary>
        public static CompactRobotPoseData FromPose(RobotPoseData pose, uint targetSeat) => new CompactRobotPoseData
        {
            RobotId = pose.RobotId,
            XCm = ToCentimeters(pose.Position.X),
            YCm = ToCentimeters(pose.Position.Y),
            ZCm = ToCentimeters(pose.Position.Z),
            YawCdeg = ToCentidegrees(pose.Yaw),
            State = pose.State,
            TargetSeat = targetSeat,
            AimProgress = ToAimByte(pose.AimProgress),
        };
    }
}
