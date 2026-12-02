using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>
    /// La gemme affichée reste sur la sphère touchable de <c>Game.Core</c> (<c>RobotBody.WeakPointOf</c>)
    /// dans toutes les animations où le robot peut être touché, et quel que soit son lacet : le joueur
    /// vise ce qu'il voit. Seuil : un quart du rayon du point faible (Soldat 3 cm, Tireur d'élite
    /// 2,5 cm), soit moins de deux pixels à 3 m sur un écran de 1080 px qui couvre 50° : à l'œil, la
    /// gemme reste centrée sur ce que la simulation touche.
    /// </summary>
    public sealed class WeakPointTrackingTests
    {
        public const float MaxDrift = 0.25f;

        private static readonly float[] Yaws = { 0f, 0.7f, MathF.PI / 2f, 2.4f, MathF.PI, -1.2f, -MathF.PI / 2f };

        public static IEnumerable<TestCaseData> Cases()
        {
            foreach (RobotType type in RobotModelsTests.Types)
            {
                foreach (string animation in new[] { "largage", "marche", "mise à couvert", "visée", "tir" })
                {
                    yield return new TestCaseData(type, animation);
                }
            }
        }

        [TestCaseSource(nameof(Cases))]
        public void The_shown_weak_point_stays_on_the_hit_sphere_whenever_the_robot_can_be_hit(RobotType type, string animation)
        {
            float worst = 0f;
            foreach (float yaw in Yaws)
            {
                var rig = new AnimatorRig(type);
                Vector3 heading = new Vector3(MathF.Sin(yaw), 0f, MathF.Cos(yaw)) * rig.Config.SpeedMetersPerSecond * AnimatorRig.Frame;
                Vector3 at = rig.Home;
                for (float t = 0f; t < 2f; t += AnimatorRig.Frame)
                {
                    RobotState state = RobotState.Advancing;
                    bool touchable = true;
                    switch (animation)
                    {
                        case "largage":
                            // Touchable dès arrival.invulnerable_s (Game.Core, RobotSystem).
                            state = t < rig.Robots.ArrivalDurationSeconds ? RobotState.Arriving : RobotState.Advancing;
                            touchable = t >= rig.Robots.ArrivalInvulnerableSeconds - 1e-4f;
                            break;
                        case "marche":
                            at += heading;
                            break;
                        case "mise à couvert":
                            // Marche vers l'abri, arrêt, repli, puis sortie de l'abri.
                            state = t < 1.5f ? RobotState.InCover : RobotState.Advancing;
                            at += t < 0.5f ? heading : Vector3.Zero;
                            break;
                        case "visée":
                            state = RobotState.Aiming;
                            break;
                        default:
                            state = RobotState.Firing;
                            break;
                    }

                    rig.Step(state, t, at, aim: Math.Clamp(t / rig.Config.AimTimeSeconds, 0f, 1f), yaw: yaw);
                    float drift = touchable ? rig.GemDrift() : 0f;
                    Assert.Less(drift, MaxDrift, $"{type}, {animation}, lacet {yaw}, {t:0.00} s");
                    worst = MathF.Max(worst, drift);
                }
            }

            TestContext.WriteLine($"{type}, {animation} : écart maximal {worst:0.000} rayon");
        }
    }
}
