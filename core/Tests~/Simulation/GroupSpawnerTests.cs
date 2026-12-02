using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Apparition d'un groupe (plafond de 12 robots, robots non placés) et lecture des
    /// tâches du backend sans jamais les attendre.</summary>
    public class GroupSpawnerTests
    {
        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        private static List<EncounterRobot> Group(int count, RobotType type = RobotType.Scout)
        {
            var group = new List<EncounterRobot>();
            for (int i = 1; i <= count; i++)
            {
                group.Add(new EncounterRobot { RobotId = (uint)i, Type = type });
            }

            return group;
        }

        private static int Spawn(FakeWorldGeometry geometry, List<EncounterRobot> group, out int unplaced, out RobotSystem robots)
        {
            robots = new RobotSystem(Config.Robots, new List<RobotEvent>());
            return new GroupSpawner(Config).Spawn(group, geometry.PlayerPosition, geometry, new SeededRandom(3), robots, out unplaced);
        }

        [Fact]
        public void Every_robot_of_a_group_appears_in_the_street()
        {
            int placed = Spawn(FakeWorldGeometry.Street(), Group(8, RobotType.Soldier), out int unplaced, out RobotSystem robots);

            Assert.Equal(8, placed);
            Assert.Equal(0, unplaced);
            Assert.Equal(8, robots.Robots.Count);
            Assert.All(robots.Robots, robot => Assert.Equal(RobotState.Arriving, robot.State));
        }

        [Fact]
        public void Never_more_than_12_robots_whatever_the_server_sends()
        {
            // Section 4, « Budget de performance » : 12 robots au maximum à l'écran.
            Assert.Equal(12, Config.Safety.MaxRobotsOnScreen);

            int placed = Spawn(FakeWorldGeometry.Street(), Group(15), out int unplaced, out RobotSystem robots);

            Assert.Equal(12, placed);
            Assert.Equal(3, unplaced);
            Assert.Equal(12u, robots.Robots[^1].Id);
        }

        [Fact]
        public void Robots_without_a_valid_point_are_counted_not_placed_badly()
        {
            // Pièce de 2 × 2 m : aucun point à 3 m du joueur.
            var closet = new FakeWorldGeometry(-1f, -1f, 1f, 1f);
            closet.AddWalls(2.5f);
            closet.PlayerPosition = new Vector3(0f, 1.6f, 0f);

            int placed = Spawn(closet, Group(3), out int unplaced, out RobotSystem robots);

            Assert.Equal(0, placed);
            Assert.Equal(3, unplaced);
            Assert.Empty(robots.Robots);
        }

        [Fact]
        public void A_duplicate_robot_id_is_counted_as_unplaced()
        {
            List<EncounterRobot> group = Group(3, RobotType.Soldier);
            group[2].RobotId = 1;

            int placed = Spawn(FakeWorldGeometry.Street(), group, out int unplaced, out RobotSystem robots);

            Assert.Equal(2, placed);
            Assert.Equal(1, unplaced);
            Assert.Equal(2, robots.Robots.Count);
        }

        [Fact]
        public void Spawner_needs_a_configuration()
        {
            Assert.Throws<ArgumentNullException>(() => new GroupSpawner(null!));
        }

        [Fact]
        public void A_completed_call_gives_its_result()
        {
            var cell = new CellInfo { ThreatLevel = 3 };

            BackendResult<CellInfo> success = BackendCalls.Unwrap(Task.FromResult(BackendResult<CellInfo>.Success(cell)));
            BackendResult<CellInfo> failure = BackendCalls.Unwrap(Task.FromResult(BackendResult<CellInfo>.Failure(BackendErrorCode.RateLimited)));

            Assert.Same(cell, success.Value);
            Assert.Equal(BackendErrorCode.RateLimited, failure.Error);
        }

        [Fact]
        public void A_faulted_or_cancelled_call_or_an_empty_result_is_an_unknown_error()
        {
            var faulted = Task.FromException<BackendResult<CellInfo>>(new InvalidOperationException("panne"));
            var cancelled = Task.FromCanceled<BackendResult<CellInfo>>(new System.Threading.CancellationToken(true));
            var empty = Task.FromResult(default(BackendResult<CellInfo>));

            BackendResult<CellInfo> fromFault = BackendCalls.Unwrap(faulted);

            Assert.Equal(BackendErrorCode.Unknown, fromFault.Error);
            Assert.Equal("panne", fromFault.Message);
            Assert.Equal(BackendErrorCode.Unknown, BackendCalls.Unwrap(cancelled).Error);
            Assert.Equal(BackendErrorCode.Unknown, BackendCalls.Unwrap(empty).Error);
        }

        [Fact]
        public void A_pending_reward_remembers_what_was_predicted()
        {
            Task<BackendResult<EncounterReward>> call = Task.FromResult(BackendResult<EncounterReward>.Failure(BackendErrorCode.Offline));

            PendingReward pending = new PendingReward(call, new EncounterStake(42, 3, 25, 60, 4)).AfterOneMoreStep();

            Assert.Same(call, pending.Call);
            Assert.Equal(42, pending.Stake.PredictedXp);
            Assert.Equal(3, pending.Stake.Streak);
            Assert.Equal(25, pending.Stake.Points);
            Assert.Equal(60, pending.Stake.RecordedScore);
            Assert.Equal(4, pending.Stake.Kills);
            Assert.Equal(1, pending.WaitedSteps);
        }
    }
}
