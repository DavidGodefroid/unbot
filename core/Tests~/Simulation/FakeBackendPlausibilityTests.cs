using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Serveur simulé : contrôles de vraisemblance d'un résumé de rencontre (section 6).</summary>
    public class FakeBackendPlausibilityTests
    {
        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        private static EncounterRequest Request(float area = 30f, string cell = "")
        {
            return new EncounterRequest { Cell = cell, PlayableAreaM2 = area, DeviceTier = DeviceTier.A };
        }

        /// <summary>Résultat d'une tâche déjà terminée, sans jamais attendre.</summary>
        private static T Now<T>(Task<T> task)
        {
            Assert.True(task.IsCompleted);
            return task.Result;
        }

        private static Encounter Deliver(FakeBackend backend, float area = 30f)
        {
            return Now(backend.RequestEncounterAsync(Request(area), CancellationToken.None)).Value!;
        }

        /// <summary>Résumé honnête : tous les robots délivrés détruits au pistolet, un tir chacun.</summary>
        private static EncounterSummary Summary(Encounter encounter, bool died = false)
        {
            var kills = new List<EncounterKill>();
            foreach (EncounterRobot robot in encounter.Robots)
            {
                kills.Add(new EncounterKill { RobotId = robot.RobotId, Weapon = WeaponId.Pistol, AtMs = 1000 * kills.Count });
            }

            return new EncounterSummary
            {
                EncounterId = encounter.EncounterId,
                DurationMs = 1000 * kills.Count,
                ShotsFired = kills.Count,
                Kills = kills,
                DamageTaken = died ? 100 : 0,
                Died = died,
            };
        }

        private static BackendResult<EncounterReward> Complete(FakeBackend backend, EncounterSummary summary)
        {
            return Now(backend.CompleteEncounterAsync(summary, CancellationToken.None));
        }

        public static IEnumerable<object[]> ImplausibleSummaries()
        {
            yield return new object[] { "moins de tirs que de kills", (System.Action<EncounterSummary>)(s => s.ShotsFired = 1) };
            yield return new object[] { "durée négative", (System.Action<EncounterSummary>)(s => s.DurationMs = -1) };
            yield return new object[] { "durée nulle avec des kills", (System.Action<EncounterSummary>)(s => s.DurationMs = 0) };
            yield return new object[] { "dégâts négatifs", (System.Action<EncounterSummary>)(s => s.DamageTaken = -1) };
            yield return new object[] { "robot jamais délivré", (System.Action<EncounterSummary>)(s => s.Kills[0].RobotId = 99) };
            yield return new object[] { "robot détruit deux fois", (System.Action<EncounterSummary>)(s => s.Kills[1].RobotId = s.Kills[0].RobotId) };
            yield return new object[] { "kill après la fin", (System.Action<EncounterSummary>)(s => s.Kills[1].AtMs = s.DurationMs + 1) };
            yield return new object[] { "kills dans le désordre", (System.Action<EncounterSummary>)(s => s.Kills[0].AtMs = 1500) };
        }

        [Theory]
        [MemberData(nameof(ImplausibleSummaries))]
        public void An_implausible_summary_is_rejected_and_credits_nothing(string why, System.Action<EncounterSummary> tamper)
        {
            var backend = new FakeBackend(Config, 1);
            backend.QueueEncounter(new[] { RobotType.Scout, RobotType.Soldier });
            EncounterSummary summary = Summary(Deliver(backend));
            tamper(summary);

            BackendResult<EncounterReward> result = Complete(backend, summary);

            Assert.True(result.Error == BackendErrorCode.Implausible, why);
            Assert.Equal(1, backend.Rejections);
            Assert.Equal(0, backend.TotalXp);
            Assert.Equal(BackendErrorCode.AlreadyCompleted, Complete(backend, summary).Error);
        }
    }
}
