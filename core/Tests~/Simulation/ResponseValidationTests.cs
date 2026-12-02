using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// ADR 0006, conséquences : les réponses du backend sont validées avant usage. Une rencontre mal
    /// formée ou vide est traitée comme une erreur du backend (groupe local, événement, code d'erreur) ;
    /// une récompense aux valeurs aberrantes est ignorée avec un événement.
    /// </summary>
    public class ResponseValidationTests
    {
        private const int MaxLevel = 30;

        // Section 5 et balance/player.json : multiplicateur de série plafonné à 3,0.
        private const float MaxMultiplier = 3.0f;

        private static Encounter Valid() => new Encounter
        {
            EncounterId = "e",
            Seed = 7,
            ThreatLevel = 2,
            Wave = 1,
            Robots = new[] { new EncounterRobot { RobotId = 1, Type = RobotType.Scout } },
            Pickups = new[] { new EncounterPickup { PickupId = 1, Type = PickupType.WeaponCrate, Weapon = WeaponId.SniperRifle } },
        };

        private static EncounterReward ValidReward() => new EncounterReward
        {
            Points = 10,
            XpTotal = 100,
            Level = 2,
            StreakScore = 10,
            Multiplier = 1.1f,
        };

        public static IEnumerable<object[]> MalformedEncounters()
        {
            yield return new object[] { "rencontre null", (Func<Encounter?>)(() => null) };
            yield return new object[] { "Robots null", (Func<Encounter?>)(() => With(e => e.Robots = null!)) };
            yield return new object[] { "robots vides", (Func<Encounter?>)(() => With(e => e.Robots = Array.Empty<EncounterRobot>())) };
            yield return new object[] { "robot null", (Func<Encounter?>)(() => With(e => e.Robots = new EncounterRobot[] { null! })) };
            yield return new object[] { "type de robot inconnu", (Func<Encounter?>)(() => With(e => e.Robots = new[] { new EncounterRobot { RobotId = 1, Type = (RobotType)4 } })) };
            yield return new object[] { "type de robot négatif", (Func<Encounter?>)(() => With(e => e.Robots = new[] { new EncounterRobot { RobotId = 1, Type = (RobotType)(-1) } })) };
            yield return new object[] { "Pickups null", (Func<Encounter?>)(() => With(e => e.Pickups = null!)) };
            yield return new object[] { "objet null", (Func<Encounter?>)(() => With(e => e.Pickups = new EncounterPickup[] { null! })) };
            yield return new object[] { "type d'objet inconnu", (Func<Encounter?>)(() => With(e => e.Pickups = new[] { new EncounterPickup { PickupId = 1, Type = (PickupType)3 } })) };
            yield return new object[] { "arme inconnue", (Func<Encounter?>)(() => With(e => e.Pickups = new[] { new EncounterPickup { PickupId = 1, Type = PickupType.WeaponCrate, Weapon = (WeaponId)3 } })) };
            yield return new object[] { "EncounterId null", (Func<Encounter?>)(() => With(e => e.EncounterId = null!)) };
            yield return new object[] { "EncounterId vide", (Func<Encounter?>)(() => With(e => e.EncounterId = string.Empty)) };
        }

        public static IEnumerable<object[]> AberrantRewards()
        {
            yield return new object[] { "récompense null", (Func<EncounterReward?>)(() => null) };
            yield return new object[] { "multiplicateur NaN", (Func<EncounterReward?>)(() => WithReward(r => r.Multiplier = float.NaN)) };
            yield return new object[] { "multiplicateur infini", (Func<EncounterReward?>)(() => WithReward(r => r.Multiplier = float.PositiveInfinity)) };
            yield return new object[] { "multiplicateur nul", (Func<EncounterReward?>)(() => WithReward(r => r.Multiplier = 0f)) };
            yield return new object[] { "niveau 0", (Func<EncounterReward?>)(() => WithReward(r => r.Level = 0)) };
            yield return new object[] { "niveau au-delà du maximum", (Func<EncounterReward?>)(() => WithReward(r => r.Level = MaxLevel + 1)) };
            yield return new object[] { "expérience négative", (Func<EncounterReward?>)(() => WithReward(r => r.XpTotal = -1)) };
            yield return new object[] { "score de série négatif", (Func<EncounterReward?>)(() => WithReward(r => r.StreakScore = -1)) };
            yield return new object[] { "points négatifs", (Func<EncounterReward?>)(() => WithReward(r => r.Points = -1)) };
            yield return new object[] { "déblocages null", (Func<EncounterReward?>)(() => WithReward(r => r.Unlocked = null!)) };
            yield return new object[] { "multiplicateur sous 1", (Func<EncounterReward?>)(() => WithReward(r => r.Multiplier = 0.99f)) };
            yield return new object[] { "multiplicateur au-delà de 3,0", (Func<EncounterReward?>)(() => WithReward(r => r.Multiplier = 3.01f)) };
            yield return new object[] { "expérience à long.MaxValue", (Func<EncounterReward?>)(() => WithReward(r => r.XpTotal = long.MaxValue)) };
            yield return new object[] { "expérience au-delà de 2^53 - 1", (Func<EncounterReward?>)(() => WithReward(r => r.XpTotal = 1L << 53)) };
            yield return new object[] { "score de série à long.MaxValue", (Func<EncounterReward?>)(() => WithReward(r => r.StreakScore = long.MaxValue)) };
            yield return new object[] { "score de série au-delà de 2^53 - 1", (Func<EncounterReward?>)(() => WithReward(r => r.StreakScore = 1L << 53)) };
            yield return new object[] { "points au-delà du score de série", (Func<EncounterReward?>)(() => WithReward(r => r.StreakScore = r.Points - 1)) };
            yield return new object[] { "arme débloquée inconnue", (Func<EncounterReward?>)(() => WithReward(r => r.Unlocked = new[] { (WeaponId)3 })) };
            yield return new object[] { "arme débloquée négative", (Func<EncounterReward?>)(() => WithReward(r => r.Unlocked = new[] { WeaponId.Pistol, (WeaponId)(-1) })) };
        }

        private static Encounter With(Action<Encounter> change)
        {
            Encounter encounter = Valid();
            change(encounter);
            return encounter;
        }

        private static EncounterReward WithReward(Action<EncounterReward> change)
        {
            EncounterReward reward = ValidReward();
            change(reward);
            return reward;
        }

        [Fact]
        public void A_well_formed_encounter_and_reward_are_accepted()
        {
            Assert.True(ResponseValidation.IsWellFormed(Valid()));
            Assert.True(ResponseValidation.IsWellFormed(With(e => e.Pickups = Array.Empty<EncounterPickup>())));
            Assert.True(ResponseValidation.IsWellFormed(ValidReward(), MaxLevel, MaxMultiplier));
            Assert.True(ResponseValidation.IsWellFormed(WithReward(r => r.Level = MaxLevel), MaxLevel, MaxMultiplier));
            Assert.True(ResponseValidation.IsWellFormed(WithReward(r => r.XpTotal = 0), MaxLevel, MaxMultiplier));
            Assert.True(ResponseValidation.IsWellFormed(WithReward(r => r.Multiplier = 1f), MaxLevel, MaxMultiplier));
            Assert.True(ResponseValidation.IsWellFormed(WithReward(r => r.Multiplier = MaxMultiplier), MaxLevel, MaxMultiplier));
            Assert.True(ResponseValidation.IsWellFormed(WithReward(r => r.XpTotal = ResponseValidation.MaxExactTotal), MaxLevel, MaxMultiplier));
            Assert.True(ResponseValidation.IsWellFormed(WithReward(r => r.StreakScore = ResponseValidation.MaxExactTotal), MaxLevel, MaxMultiplier));
            Assert.True(ResponseValidation.IsWellFormed(WithReward(r => r.Unlocked = new[] { WeaponId.Pistol, WeaponId.SniperRifle }), MaxLevel, MaxMultiplier));
        }

        [Theory]
        [MemberData(nameof(MalformedEncounters))]
        public void A_malformed_encounter_is_rejected(string name, Func<Encounter?> make)
        {
            Assert.False(ResponseValidation.IsWellFormed(make()), name);
        }

        [Theory]
        [MemberData(nameof(AberrantRewards))]
        public void An_aberrant_reward_is_rejected(string name, Func<EncounterReward?> make)
        {
            Assert.False(ResponseValidation.IsWellFormed(make(), MaxLevel, MaxMultiplier), name);
        }

        [Theory]
        [MemberData(nameof(MalformedEncounters))]
        public void A_malformed_encounter_becomes_a_local_group_and_never_throws_from_Step(string name, Func<Encounter?> make)
        {
            var backend = new StubBackend();
            backend.OnRequest = request => Task.FromResult(backend.Requests.Count == 1
                ? BackendResult<Encounter>.Success(make()!)
                : BackendResult<Encounter>.Success(StubBackend.Encounter("ok", 3, RobotType.Scout)));
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend);

            world.StartFirstGroup();

            Assert.Equal(EncounterPhase.Active, world.Sim.EncounterPhase);
            Assert.False(world.Sim.IsEncounterCredited);
            Assert.Equal(BackendErrorCode.Unknown, world.Sim.LastBackendError);
            // Une valeur null ne passe pas BackendResult.Success : l'appel échoue, sans succès à refuser.
            List<GameEvent> invalid = world.Of(GameEventKind.InvalidBackendResponse);
            Assert.Equal(make() == null ? 0 : 1, invalid.Count);
            Assert.All(invalid, e => Assert.Equal(0, e.Detail));
            Assert.Equal((int)BackendErrorCode.Unknown, Assert.Single(world.Of(GameEventKind.PlayingOffline)).Detail);
            Assert.True(world.Sim.PlacedRobots > 0, name);
            world.Play(30 * GameSimulation.StepsPerSecond);
        }

        [Theory]
        [MemberData(nameof(AberrantRewards))]
        public void An_aberrant_reward_is_ignored_with_an_event(string name, Func<EncounterReward?> make)
        {
            var backend = new StubBackend
            {
                OnComplete = summary => Task.FromResult(BackendResult<EncounterReward>.Success(make()!)),
            };
            backend.OnRequest = request => Task.FromResult(BackendResult<Encounter>.Success(StubBackend.Encounter("e" + backend.Requests.Count, 3, RobotType.Scout)));
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend);
            world.StartFirstGroup();
            Assert.True(world.StepUntil(() => world.Robot(1)!.State != RobotState.Arriving, 5));
            long confirmed = world.Sim.ConfirmedXp;
            int level = world.Sim.Level;

            Assert.True(world.Kill(1));
            world.Step(2);

            // Rien du contenu aberrant n'est appliqué : la prédiction reste, non confirmée.
            List<GameEvent> invalid = world.Of(GameEventKind.InvalidBackendResponse);
            Assert.Equal(make() == null ? 0 : 1, invalid.Count);
            Assert.All(invalid, e => Assert.Equal(1, e.Detail));
            Assert.Equal(confirmed, world.Sim.ConfirmedXp);
            Assert.True(world.Sim.Level >= level, name);
            Assert.Equal(make() == null ? 0 : 10, world.Sim.UnconfirmedXp);
            Assert.Equal(10, world.Sim.StreakScore);
            Assert.True(float.IsFinite(world.Sim.Multiplier));
            Assert.Null(world.Sim.LastReward);
            Assert.Equal(BackendErrorCode.Unknown, world.Sim.LastBackendError);
            Assert.DoesNotContain(world.Of(GameEventKind.RewardReceived), e => e.Flag);
        }
    }
}
