using System;
using System.Collections.Generic;
using System.Reflection;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// L'empreinte couvre l'état de réconciliation avec le serveur : deux parties qui ne diffèrent que
    /// par ce qui attend une récompense, ce qui reste non confirmé, le drapeau de l'ADR 0006, la
    /// dernière rencontre réglée ou les numéros de série et de résumé n'ont pas la même empreinte.
    /// Chaque champ est changé seul, par réflexion, sur une partie arrêtée entre deux pas.
    /// </summary>
    public class FingerprintReconciliationTests
    {
        private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        /// <summary>Partie en ligne, premier groupe détruit, sa récompense encore attendue.</summary>
        private static SimWorld Waiting()
        {
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.LatencySteps = 60;
            world.Backend.QueueEncounter(new[] { RobotType.Scout });
            Assert.True(world.StepUntil(() => world.Sim.EncounterPhase == EncounterPhase.Active, 10));
            Assert.True(world.StepUntil(() => world.Robot(1)!.State != RobotState.Arriving, 5));
            Assert.True(world.Kill(1));
            world.Step();
            Assert.Equal(EncounterPhase.Intermission, world.Sim.EncounterPhase);
            return world;
        }

        private static FieldInfo Field(string name)
        {
            return typeof(GameSimulation).GetField(name, Private) ?? throw new InvalidOperationException(name);
        }

        public static IEnumerable<object[]> ScalarFields()
        {
            yield return new object[] { "_pendingXp", 12345L };
            yield return new object[] { "_confirmedSequence", 7 };
            yield return new object[] { "_summarySequence", 9 };
            yield return new object[] { "_streakEndUndeclared", true };
            yield return new object[] { "_requestDeclaresStreakEnd", true };
            yield return new object[] { "_lowerOnlyFromStreak", 3 };
            yield return new object[] { "_lastCompletedId", "autre" };
            yield return new object[] { "_streakGeneration", 4 };
            yield return new object[] { "_redeliveryRetries", 2 };
        }

        [Theory]
        [MemberData(nameof(ScalarFields))]
        public void Each_reconciliation_field_is_in_the_fingerprint(string name, object value)
        {
            SimWorld world = Waiting();
            ulong before = world.Sim.ComputeFingerprint();
            FieldInfo field = Field(name);
            object? old = field.GetValue(world.Sim);
            Assert.NotEqual(value, old);

            field.SetValue(world.Sim, value);
            Assert.NotEqual(before, world.Sim.ComputeFingerprint());

            field.SetValue(world.Sim, old);
            Assert.Equal(before, world.Sim.ComputeFingerprint());
        }

        [Fact]
        public void The_wait_and_stake_of_each_awaited_reward_are_in_the_fingerprint()
        {
            SimWorld world = Waiting();
            var calls = (List<PendingReward>)Field("_rewardCalls").GetValue(world.Sim)!;
            PendingReward awaited = Assert.Single(calls);
            ulong before = world.Sim.ComputeFingerprint();

            calls[0] = awaited.AfterOneMoreStep();
            Assert.NotEqual(before, world.Sim.ComputeFingerprint());

            calls[0] = awaited.Settled();
            Assert.NotEqual(before, world.Sim.ComputeFingerprint());

            calls[0] = awaited;
            Assert.Equal(before, world.Sim.ComputeFingerprint());
        }

        [Fact]
        public void Unconfirmed_stakes_are_in_the_fingerprint()
        {
            SimWorld world = Waiting();
            var unconfirmed = (List<EncounterStake>)Field("_unconfirmed").GetValue(world.Sim)!;
            ulong before = world.Sim.ComputeFingerprint();

            unconfirmed.Add(new EncounterStake(0, 0, 0, 0, 0, 1));
            ulong one = world.Sim.ComputeFingerprint();
            Assert.NotEqual(before, one);

            unconfirmed[0] = new EncounterStake(0, 0, 0, 0, 0, 2);
            Assert.NotEqual(one, world.Sim.ComputeFingerprint());
        }

        [Fact]
        public void Known_encounters_are_in_the_fingerprint()
        {
            SimWorld world = Waiting();
            ulong before = world.Sim.ComputeFingerprint();
            var known = (string[])Field("_knownEncounters").GetValue(world.Sim)!;
            string first = known[0];
            known[0] = "autre";
            Assert.NotEqual(before, world.Sim.ComputeFingerprint());
            known[0] = first;
            Assert.Equal(before, world.Sim.ComputeFingerprint());
        }
    }
}
