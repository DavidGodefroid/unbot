using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Pilier 2, la couverture réelle (section 4, « Règle de couverture ») et la mort en
    /// solo (section 2, « Vie, soin, mort »).</summary>
    public class CoverAndDeathTests
    {
        /// <summary>Met le joueur, debout, sur la case libre la plus proche de lui d'où la ligne du canon
        /// du robot est coupée, à 1,5 m au moins du robot. Rend faux s'il n'y en a pas.</summary>
        private static bool Hide(SimWorld world, Robot robot)
        {
            Vector3 from = world.Pose.Position;
            Vector3? best = null;
            for (float z = -2.5f; z < 2.6f; z += 0.2f)
            {
                for (float x = -2.3f; x < 2.4f; x += 0.2f)
                {
                    var spot = new Vector3(x, 1.6f, z);
                    if (world.Geometry.IsWalkable(spot)
                        && !world.Geometry.IsLineClear(robot.Muzzle, spot)
                        && Vector3.Distance(spot, robot.Position) >= 1.5f
                        && (best == null || Vector3.Distance(spot, from) < Vector3.Distance(best.Value, from)))
                    {
                        best = spot;
                    }
                }
            }

            if (best.HasValue)
            {
                world.Teleport(best.Value.X, best.Value.Z);
            }

            return best.HasValue;
        }

        // Section 4 : « à couvert » quand aucun robot vivant n'a de ligne dégagée vers la caméra.
        [Theory]
        [InlineData(FakeBackendMode.Online)]
        [InlineData(FakeBackendMode.Offline)]
        public void In_an_open_room_the_player_is_out_of_cover_at_the_very_step_a_group_appears(FakeBackendMode mode)
        {
            // Pièce nue : les robots apparaissent en vue. Hors connexion, le groupe est créé à la fin du
            // pas (fin du scan, puis fin du délai entre deux groupes) : « à couvert » avait un pas de retard.
            var world = new SimWorld(SimWorld.OpenRoom(), mode: mode);
            var coverAtStart = new List<bool>();
            world.AfterStep = () =>
            {
                if (world.Sim.Events.Any(e => e.Kind == GameEventKind.GroupStarted && e.Amount > 0))
                {
                    coverAtStart.Add(world.Sim.InCover);
                }
            };

            world.StartFirstGroup();
            foreach (uint id in world.Sim.Robots.Select(robot => robot.Id).ToList())
            {
                world.StepUntil(() => world.Robot(id)!.State != RobotState.Arriving, 5);
                Assert.True(world.Kill(id));
            }

            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 45));
            Assert.Equal(new List<bool> { false, false }, coverAtStart);
        }

        [Fact]
        public void In_the_open_the_player_loses_health_and_behind_the_bookshelf_shots_are_blocked_and_health_regenerates_to_50()
        {
            var world = new SimWorld(FakeWorldGeometry.LivingRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Brute });
            world.StartFirstGroup();
            Robot brute = world.Robot(1)!;

            // À découvert, immobile au milieu du salon : la Brute touche à chaque tir (30 par tir).
            Assert.True(world.StepUntil(() => world.Sim.Health <= 40, 60));
            List<GameEvent> hits = world.Of(GameEventKind.PlayerDamaged);
            Assert.Equal(2, hits.Count);
            Assert.All(hits, hit => Assert.Equal(30, hit.Amount));
            Assert.Equal((70, 40), (hits[0].Detail, hits[1].Detail));
            Assert.All(world.Of(GameEventKind.RobotShot), shot => Assert.True(shot.Flag && shot.Detail == (int)RobotShotOutcome.Hit));
            Assert.All(hits, hit => Assert.True(Vector3.Dot(hit.Direction, Vector3.Normalize(hit.Position - world.Pose.Position)) > 0.999f));
            Assert.False(world.Sim.InCover);
            uint lastHit = hits[1].Step;

            // Le joueur passe derrière la bibliothèque pendant la visée suivante, et y reste : il se
            // replace chaque fois que la Brute, qui le contourne, retrouve une ligne dégagée.
            Assert.True(world.StepUntil(() => brute.State == RobotState.Aiming && brute.AimProgress >= 0.5f, 30));
            int hidden = world.Log.Count;
            int exposedSteps = 0;
            while (world.Sim.StepCount < lastHit + SimWorld.Steps(8))
            {
                if (world.Geometry.IsLineClear(brute.Muzzle, world.Pose.Position))
                {
                    Assert.True(Hide(world, brute), "aucun point à couvert dans le salon");
                }

                world.Step();
                exposedSteps += world.Sim.InCover ? 0 : 1;
                if (world.Sim.StepCount == lastHit + SimWorld.Steps(4) - 1)
                {
                    // Section 2 : rien ne remonte avant 4 s sans dégât, le pas du dégât compris.
                    Assert.Equal(40f, world.Sim.HealthExact);
                }
            }

            // Tir bloqué : la ligne du canon à la caméra traverse la bibliothèque (x de −2,4 à −1,2, z de 0,8 à 1,2).
            List<GameEvent> shots = world.Log.Skip(hidden).Where(e => e.Kind == GameEventKind.RobotShot).ToList();
            Assert.NotEmpty(shots);
            Assert.All(shots, shot => Assert.True(!shot.Flag && shot.Detail == (int)RobotShotOutcome.Blocked));
            Assert.True(world.Geometry.Raycast(shots[0].Position, shots[0].Direction, 10f, out GeometryHit wall));
            Assert.InRange(wall.Point.X, -2.41f, -1.19f);
            Assert.InRange(wall.Point.Z, 0.79f, 1.21f);
            Assert.DoesNotContain(world.Log.Skip(hidden), e => e.Kind == GameEventKind.PlayerDamaged);

            // 5 par seconde à couvert, plafond 50 : 40 + 5 × 4 s dépasserait, la vie s'arrête à 50.
            Assert.InRange(exposedSteps, 0, 30);
            Assert.Equal(50f, world.Sim.HealthExact);
            Assert.Equal(50, world.Sim.Health);
            Assert.True(world.Sim.InCover);
        }

        [Fact]
        public void Death_in_solo_ends_the_streak_loses_lent_weapons_and_recovers_for_60_seconds_before_a_new_scan()
        {
            Assert.Equal(60f, SimWorld.Config.Player.SoloRecoverySeconds);
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Scout, RobotType.Brute }, WeaponId.AssaultRifle);
            world.StartFirstGroup();

            // La caisse d'arme de la rencontre prête le fusil d'assaut avec 60 munitions (annexe A).
            world.Step();
            GameEvent crate = Assert.Single(world.Of(GameEventKind.PickupSpawned));
            world.Teleport(crate.Position.X, crate.Position.Z);
            world.Step();
            Assert.True(world.Sim.HasWeapon(WeaponId.AssaultRifle));
            Assert.Equal(30, world.Sim.MagazineOf(WeaponId.AssaultRifle));
            Assert.Equal(30, world.Sim.ReserveOf(WeaponId.AssaultRifle));
            world.StepUntil(() => world.Robot(1)!.State != RobotState.Arriving, 5);
            Assert.True(world.Kill(1));
            Assert.Equal(10, world.Sim.StreakScore);

            // Le joueur ne bouge plus : la Brute le tue.
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) == 1, 120));
            GameEvent died = world.Of(GameEventKind.PlayerDied)[0];
            Assert.Equal(10, died.Amount);
            Assert.Equal(GameState.Recovering, world.Sim.State);
            Assert.Equal(0, world.Sim.Health);
            Assert.Equal(0, world.Sim.StreakScore);
            Assert.Equal(0, world.Sim.StreakKills);
            Assert.Equal(1f, world.Sim.Multiplier);
            Assert.Equal(10, world.Sim.LastStreakScore);
            Assert.Equal(10, world.Sim.PredictedBestStreakScore);
            Assert.Equal(0, world.Sim.BestStreakScore);
            Assert.False(world.Sim.HasWeapon(WeaponId.AssaultRifle));
            Assert.Equal(WeaponId.Pistol, world.Sim.Weapon);
            Assert.Empty(world.Sim.Robots);
            Assert.Equal(EncounterPhase.None, world.Sim.EncounterPhase);
            Assert.Equal(60f, world.Sim.RecoverySecondsRemaining, 3);

            // Le résumé part avec « died » ; l'expérience des robots détruits est conservée.
            EncounterSummary summary = Assert.Single(world.Backend.Summaries);
            Assert.True(summary.Died);
            Assert.Equal(1u, Assert.Single(summary.Kills).RobotId);
            Assert.Equal(world.Of(GameEventKind.PlayerDamaged).Sum(e => e.Amount), summary.DamageTaken);
            Assert.True(summary.DamageTaken >= 100);
            GameEvent ended = Assert.Single(world.Of(GameEventKind.GroupEnded));
            Assert.False(ended.Flag);
            Assert.Equal(1, ended.Amount);
            world.Step();
            Assert.Equal(10, world.Sim.TotalXp);
            Assert.Equal(10, world.Sim.ConfirmedXp);

            // 60 s de récupération, pas un pas de moins, puis retour au scan avec toute la vie.
            world.Step(1798);
            Assert.Equal(GameState.Recovering, world.Sim.State);
            world.Step();
            Assert.Equal(GameState.Scanning, world.Sim.State);
            Assert.Equal(died.Step + 1800, Assert.Single(world.Of(GameEventKind.PlayerRecovered)).Step);
            Assert.Equal(100, world.Sim.Health);

            world.Step(91);
            Assert.Equal(GameState.Combat, world.Sim.State);
            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.Equal(1, world.Sim.Wave);
            Assert.Equal(0, world.Sim.GroupsDestroyedInStreak);
        }

        [Fact]
        public void Recovery_goes_on_during_a_pause_but_the_scan_waits_for_the_resume()
        {
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Brute });
            Assert.True(world.StepUntil(() => world.Sim.State == GameState.Recovering, 120));
            world.Pose.IsTracking = false;

            world.Step(1800);

            // Règle de Game.Core.Player : la pause ne gèle pas la minuterie de récupération.
            Assert.Equal(GameState.Paused, world.Sim.State);
            Assert.Equal(GameState.Scanning, world.Sim.Phase);
            Assert.Equal(1, world.Count(GameEventKind.PlayerRecovered));
            Assert.Equal(0f, world.Sim.ScanSeconds);

            world.Pose.IsTracking = true;
            world.Step(new PlayerInput(resume: true));
            world.Step(89);
            Assert.Equal(GameState.Scanning, world.Sim.State);
            world.Step();
            Assert.Equal(GameState.Combat, world.Sim.State);
            Assert.Equal(100, world.Sim.Health);
        }

        [Fact]
        public void Health_never_goes_below_zero_and_a_dead_player_takes_no_more_damage()
        {
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Soldier, RobotType.Soldier, RobotType.Soldier });
            Assert.True(world.StepUntil(() => world.Sim.State == GameState.Recovering, 300));

            // La vie ne descend jamais sous zéro et aucun dégât n'est compté après la mort.
            List<GameEvent> hits = world.Of(GameEventKind.PlayerDamaged);
            Assert.Equal(0, hits[^1].Detail);
            Assert.All(hits, hit => Assert.InRange(hit.Detail, 0, 100));
            Assert.Equal(hits.Sum(hit => hit.Amount), world.Sim.LastSummary!.DamageTaken);
            Assert.Equal(hits.Count, world.Log.Count(e => e.Kind == GameEventKind.RobotShot && e.Flag));
        }
    }
}
