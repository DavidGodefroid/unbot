using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Serveur simulé : composition comme le serveur, contrôle du résumé, récompense.</summary>
    public class FakeBackendEncounterTests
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

        [Fact]
        public void Online_encounter_follows_the_spawn_rules_of_the_spec()
        {
            var backend = new FakeBackend(Config, 1);

            Encounter encounter = Deliver(backend, 34.5f);

            // Section 2 : 4 à 6 robots entre 20 et 100 m² ; docs/rpc.md : menace 2 sans cellule, rang 1, graine sur 63 bits.
            Assert.InRange(encounter.Robots.Count, 4, 6);
            Assert.Equal(2, encounter.ThreatLevel);
            Assert.Equal(1, encounter.Wave);
            Assert.Equal("fake-1", encounter.EncounterId);
            Assert.True(encounter.Seed < 1UL << 63);
            Assert.Same(encounter, Assert.Single(backend.Delivered));
            Assert.Equal(1, backend.EncounterRequests);
        }

        [Fact]
        public void A_known_cell_sets_the_threat_of_the_encounter()
        {
            var backend = new FakeBackend(Config, 1) { ThreatLevel = 4 };

            Encounter encounter = Now(backend.RequestEncounterAsync(Request(cell: "891f1d48a37ffff"), CancellationToken.None)).Value!;

            Assert.Equal(4, encounter.ThreatLevel);
            Assert.Throws<System.ArgumentNullException>(() => backend.QueueEncounter(null!));
        }

        [Fact]
        public void Same_seed_delivers_the_same_encounters()
        {
            Encounter a = Deliver(new FakeBackend(Config, 5));
            Encounter b = Deliver(new FakeBackend(Config, 5));
            Encounter c = Deliver(new FakeBackend(Config, 6));

            Assert.Equal(a.Seed, b.Seed);
            Assert.Equal(a.Robots.Count, b.Robots.Count);
            Assert.NotEqual(a.Seed, c.Seed);
        }

        [Theory]
        [InlineData(0f)]
        [InlineData(-3f)]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        public void A_playable_area_that_is_not_strictly_positive_is_refused(float area)
        {
            var backend = new FakeBackend(Config, 1);

            BackendResult<Encounter> result = Now(backend.RequestEncounterAsync(Request(area), CancellationToken.None));

            Assert.Equal(BackendErrorCode.InvalidArgument, result.Error);
            Assert.Empty(backend.Delivered);
        }

        [Fact]
        public void A_scripted_encounter_replaces_the_generated_composition_once()
        {
            var backend = new FakeBackend(Config, 1);
            backend.QueueEncounter(new[] { RobotType.Brute, RobotType.Scout }, WeaponId.SniperRifle);

            Encounter scripted = Deliver(backend);
            Encounter generated = Deliver(backend);

            Assert.Equal(new[] { RobotType.Brute, RobotType.Scout }, new[] { scripted.Robots[0].Type, scripted.Robots[1].Type });
            Assert.Equal(new uint[] { 1, 2 }, new[] { scripted.Robots[0].RobotId, scripted.Robots[1].RobotId });
            EncounterPickup crate = Assert.Single(scripted.Pickups);
            Assert.Equal(PickupType.WeaponCrate, crate.Type);
            Assert.Equal(WeaponId.SniperRifle, crate.Weapon);
            Assert.InRange(generated.Robots.Count, 4, 6);
        }

        [Fact]
        public void An_honest_summary_is_credited_with_the_streak_multiplier()
        {
            var backend = new FakeBackend(Config, 1);
            backend.QueueEncounter(new[] { RobotType.Scout, RobotType.Soldier, RobotType.Scout });
            Encounter encounter = Deliver(backend);

            EncounterReward reward = Complete(backend, Summary(encounter)).Value!;

            // Section 2 : 10 × 1,0 + 25 × 1,1 (27,5 arrondi à 28) + 10 × 1,2 = 50 ; l'expérience vaut les points.
            Assert.Equal(50, reward.Points);
            Assert.Equal(50, reward.XpTotal);
            Assert.Equal(1, reward.Level);
            Assert.Equal(50, reward.StreakScore);
            Assert.Equal(1.3f, reward.Multiplier, 3);
            Assert.Empty(reward.Unlocked);
            Assert.Equal(1, backend.GroupsDestroyedInStreak);
            Assert.Equal(50, backend.TotalXp);
            Assert.Equal(2, Deliver(backend).Wave);
        }

        [Fact]
        public void A_level_gained_unlocks_its_weapon_and_shows_in_the_profile()
        {
            var backend = new FakeBackend(Config, 1, totalXp: 890);
            backend.QueueEncounter(new[] { RobotType.Scout });

            EncounterReward reward = Complete(backend, Summary(Deliver(backend))).Value!;
            PlayerProfile profile = Now(backend.GetProfileAsync(CancellationToken.None)).Value!;

            // Annexe A : niveau 3 à 900 points d'expérience, fusil d'assaut au niveau 3.
            Assert.Equal(3, reward.Level);
            Assert.Equal(new[] { WeaponId.AssaultRifle }, reward.Unlocked);
            Assert.Equal(3, backend.Level);
            Assert.Equal(900, profile.Xp);
            Assert.Equal(1800, profile.XpNextLevel);
            Assert.Equal(new[] { WeaponId.Pistol, WeaponId.AssaultRifle }, profile.UnlockedWeapons);
            Assert.Equal(1, profile.TotalKills);
            Assert.Equal(10, profile.BestStreak);
        }

        [Fact]
        public void A_death_ends_the_streak_on_the_server()
        {
            var backend = new FakeBackend(Config, 1);
            backend.QueueEncounter(new[] { RobotType.Scout });

            EncounterReward reward = Complete(backend, Summary(Deliver(backend), died: true)).Value!;

            Assert.Equal(10, reward.StreakScore);
            Assert.Equal(1f, reward.Multiplier);
            Assert.Equal(0, backend.StreakScore);
            Assert.Equal(0, backend.GroupsDestroyedInStreak);
            Assert.Equal(10, backend.TotalXp);
        }

        [Fact]
        public void An_encounter_is_completed_once_and_only_if_it_was_delivered()
        {
            var backend = new FakeBackend(Config, 1);
            Encounter encounter = Deliver(backend);

            Assert.True(Complete(backend, Summary(encounter)).IsSuccess);
            Assert.Equal(BackendErrorCode.AlreadyCompleted, Complete(backend, Summary(encounter)).Error);
            Assert.Equal(BackendErrorCode.NotFound, Complete(backend, new EncounterSummary { EncounterId = "inconnue" }).Error);
            Assert.Equal(3, backend.CompleteCalls);
            Assert.Equal(3, backend.Summaries.Count);
        }
    }
}
