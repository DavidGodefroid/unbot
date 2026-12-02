using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using NUnit.Framework;
using static Game.App.Tests.SquadSessionTests;

namespace Game.App.Tests
{
    /// <summary>
    /// Issue #22 : en escouade, la balle part dans le cône de dispersion de l'arme, tiré par le même code
    /// qu'en solo (<see cref="PlayerShot"/>, <see cref="SpreadCone"/>) avec le hasard de tir de la session,
    /// et le <c>ShotClaim</c> porte cette direction dispersée, que la règle de visée du serveur accepte.
    /// </summary>
    public sealed class SquadSpreadTests
    {
        private static readonly YawFrame Guest = new YawFrame(0.52f, new Vector3(2f, 0, -1f));
        private static readonly Vector3 Eye = new Vector3(-0.5f, SquadYard.StandingEye, -3.2f);

        // Règle de server/internal/squad/plausible.go (aimed) et shots.go (plausible), recopiée.
        private const double AimToleranceDeg = 10.0;
        private const double RobotDriftM = 1.0;
        private const double DistanceToleranceM = 3.0;

        [TestCase(1, WeaponId.Pistol, false, 1f)]
        [TestCase(3, WeaponId.AssaultRifle, false, 5f)]
        [TestCase(8, WeaponId.SniperRifle, false, 3f)]
        [TestCase(8, WeaponId.SniperRifle, true, 0.1f)]
        public void The_bullet_spreads_like_solo_with_the_weapon_and_the_zoom(int level, WeaponId weapon, bool zoom, float maxDegrees)
        {
            var rig = new Rig(Guest, level: level);
            Pose squadCamera = Aim(Eye, Eye + new Vector3(0.3f, 0.2f, 1f));
            List<Vector3> directions = Fire(rig, squadCamera, weapon, zoom, 20);

            // Référence : la même suite d'entrées rejouée sur l'arsenal et le hasard de Game.Core (solo).
            var arsenal = new PlayerArsenal(SessionRig.Balance.Weapons, level);
            arsenal.AddAmmoCrate();
            var random = new SeededRandom(7UL, SquadSession.ShotStream);
            Pose local = Guest.SquadToLocal(squadCamera);
            var expected = new List<Vector3>();
            foreach (WeaponInput input in Inputs(weapon, zoom, 20))
            {
                if (PlayerShot.Step(arsenal, 1f / 30, input, local, random, rig.Yard, Array.Empty<ShotTarget>(), out FiredShot shot))
                {
                    expected.Add(shot.Direction);
                }
            }

            Assert.AreEqual(expected.Count, directions.Count);
            Assert.GreaterOrEqual(directions.Count, 5);
            float widest = 0f;
            for (int i = 0; i < directions.Count; i++)
            {
                Assert.Less(Vector3.Distance(expected[i], directions[i]), 1e-5f, $"balle {i} : même tirage qu'en solo");
                widest = MathF.Max(widest, Degrees(local.Forward, directions[i]));
            }

            Assert.LessOrEqual(widest, maxDegrees + 1e-3f, "jamais hors du cône de l'arme");
            Assert.Greater(widest, maxDegrees * 0.5f, "le cône est bien ouvert, pas l'axe de la caméra");
        }

        [Test]
        public void The_spread_is_deterministic_for_a_seed()
        {
            Pose squadCamera = Aim(Eye, Eye + new Vector3(-0.2f, 0.1f, 1f));
            List<Vector3> first = Fire(new Rig(Guest, level: 3, seed: 42UL), squadCamera, WeaponId.AssaultRifle, false, 15);
            List<Vector3> again = Fire(new Rig(Guest, level: 3, seed: 42UL), squadCamera, WeaponId.AssaultRifle, false, 15);
            List<Vector3> other = Fire(new Rig(Guest, level: 3, seed: 43UL), squadCamera, WeaponId.AssaultRifle, false, 15);
            Assert.AreEqual(first.Count, again.Count);
            Assert.IsTrue(first.Zip(again, (a, b) => a == b).All(same => same), "même graine : mêmes balles");
            Assert.IsFalse(first.Zip(other, (a, b) => a == b).Any(same => same), "autre graine : autres balles");
        }

        [TestCase(1, WeaponId.Pistol, false)]
        [TestCase(3, WeaponId.AssaultRifle, false)]
        [TestCase(8, WeaponId.SniperRifle, false)]
        [TestCase(8, WeaponId.SniperRifle, true)]
        public void The_server_aim_rule_accepts_every_dispersed_hit(int level, WeaponId weapon, bool zoom)
        {
            BalanceConfig balance = SessionRig.Balance;
            int claims = 0;
            int offAxis = 0;
            foreach (Vector3 robotAt in new[] { new Vector3(0, 0, 2), new Vector3(-4f, 0, 4f), new Vector3(1.5f, 0, 6f), new Vector3(3f, 1.5f, 9f) })
            {
                foreach (RobotType type in new[] { RobotType.Soldier, RobotType.Scout })
                {
                    uint id = type == RobotType.Soldier ? 1u : 2u;
                    var rig = new Rig(Guest, level: level, seed: (ulong)(claims + 11));
                    rig.Remote.Robots.Add(new SquadRobotPose(id, robotAt, 0f, RobotState.InCover, 0, 0f));
                    RobotConfig body = balance.Robots[type];
                    Vector3 center = RobotBody.CenterOf(body, robotAt);
                    Fire(rig, Aim(Eye, center), weapon, zoom, 12);
                    foreach (ShotClaimMessage claim in rig.Match.SentOf<ShotClaimMessage>())
                    {
                        claims++;
                        Assert.AreEqual(id, claim.RobotId);
                        Assert.AreEqual(weapon, claim.Weapon);
                        Assert.AreEqual(1f, claim.Direction.Length(), 1e-4f);
                        Assert.IsTrue(ServerAimed(claim.Origin, claim.Direction, robotAt, body), $"{type} en {robotAt} : visée refusée");
                        Assert.LessOrEqual(Math.Abs(Vector3.Distance(claim.Origin, robotAt) - claim.Distance), DistanceToleranceM);
                        offAxis += Degrees(Vector3.Normalize(center - claim.Origin), claim.Direction) > 0.05f ? 1 : 0;
                    }
                }
            }

            Assert.Greater(claims, 10);
            Assert.Greater(offAxis, 0, "les touches déclarées portent la direction dispersée");
        }

        /// <summary><c>aimed</c> de server/internal/squad/plausible.go : centre à mi-hauteur au-dessus de la
        /// position (même pour un robot volant), tolérance de 10° plus le demi-angle du corps élargi.</summary>
        private static bool ServerAimed(Vector3 origin, Vector3 direction, Vector3 robot, RobotConfig body)
        {
            double half = body.BodyHeightMeters / 2.0;
            Vector3 to = new Vector3(robot.X, (float)(robot.Y + half), robot.Z) - origin;
            double d = to.Length();
            double cos = Vector3.Dot(to, direction) / (d * direction.Length());
            double angle = Math.Acos(Math.Max(-1, Math.Min(1, cos))) * 180 / Math.PI;
            return angle <= AimToleranceDeg + (Math.Atan2(half + body.BodyRadiusMeters + RobotDriftM, d) * 180 / Math.PI);
        }

        /// <summary>Tire <paramref name="steps"/> pas et rend la direction de chaque balle partie (repère local).</summary>
        private static List<Vector3> Fire(Rig rig, Pose squadCamera, WeaponId weapon, bool zoom, int steps)
        {
            rig.Session.Arsenal.AddAmmoCrate();
            var directions = new List<Vector3>();
            foreach (WeaponInput input in Inputs(weapon, zoom, steps))
            {
                rig.Step(squadCamera, input);
                if (rig.Session.LastShot.HasValue)
                {
                    directions.Add(rig.Session.LastShotDirection);
                }
            }

            return directions;
        }

        /// <summary>Changement d'arme, puis une pression par cadence de l'arme ; le fusil d'assaut tient la
        /// détente (rafale : la dispersion grandit à chaque balle jusqu'au maximum).</summary>
        private static IEnumerable<WeaponInput> Inputs(WeaponId weapon, bool zoom, int shots)
        {
            if (weapon != WeaponId.Pistol)
            {
                yield return new WeaponInput(switchTo: weapon);
                for (int i = 0; i < 20; i++)
                {
                    yield return new WeaponInput(zoom: zoom);
                }
            }

            int every = weapon == WeaponId.SniperRifle ? 45 : weapon == WeaponId.Pistol ? 10 : 4;
            for (int i = 0; i < shots * every; i++)
            {
                bool press = i % every == 0;
                yield return new WeaponInput(press || weapon == WeaponId.AssaultRifle, press, zoom: zoom);
            }
        }

        private static float Degrees(Vector3 a, Vector3 b)
        {
            float cos = Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b));
            return MathF.Acos(MathF.Max(-1f, MathF.Min(1f, cos))) * (180f / MathF.PI);
        }
    }
}
