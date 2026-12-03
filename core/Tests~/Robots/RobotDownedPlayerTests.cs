using Game.Core.Contracts;
using Game.Core.Robots;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Annexe B : « un joueur à terre n'est jamais visé », y compris en pleine visée ou en pleine rafale.</summary>
    public class RobotDownedPlayerTests
    {
        [Fact]
        public void A_downed_player_is_never_targeted_and_is_dropped_at_once()
        {
            RobotWorld world = new RobotWorld().Player("p1", 0f, 0f).Player("p2", 20f, 0f);
            Robot brute = world.Arrived(RobotType.Brute, 0f, 4f);
            world.TickUntil(brute, RobotState.Aiming);
            Assert.Equal("p1", brute.TargetPlayerId);

            world.Player("p1", 0f, 0f, standing: false);
            world.Tick();
            Assert.Equal(RobotState.Advancing, brute.State);
            Assert.False(brute.HasAttackToken);
            Assert.Single(world.Of(RobotEventKind.AimInterrupted));

            world.Tick();
            Assert.Equal("p2", brute.TargetPlayerId);
            world.TickUntil(brute, RobotState.Firing);
            Assert.All(world.Of(RobotEventKind.Fired), shot => Assert.Equal("p2", shot.PlayerId));

            // Relevé, p1 redevient une cible possible, mais pas avant les 4 s de p2.
            world.Player("p1", 20f, 4f);
            world.Tick();
            Assert.Equal("p2", brute.TargetPlayerId);
        }

        [Fact]
        public void A_player_going_down_mid_burst_stops_the_burst()
        {
            RobotWorld world = new RobotWorld().Player("p1", 0f, 0f);
            Robot soldier = world.Arrived(RobotType.Soldier, 0f, 6f);
            world.TickUntil(soldier, RobotState.Firing);

            world.Player("p1", 0f, 0f, standing: false);
            world.Tick(RobotWorld.Steps(2f));

            Assert.Single(world.Of(RobotEventKind.Fired));
            Assert.False(soldier.HasAttackToken);
            Assert.Null(soldier.TargetPlayerId);
        }

        /// <summary>
        /// Annexe B, état Tir : « rend son jeton, attend sa pause entre deux tirs, puis Repositionnement ». Une rafale
        /// coupée par la perte de sa cible a tiré : la pause (<c>shot_cooldown_s</c>) puis une visée complète suivent sa
        /// DERNIÈRE balle avant le tir suivant, comme le serveur l'exige (<c>robotMayFire</c>, sinon <c>FIRE_RATE</c>,
        /// #23), quelle que soit la balle après laquelle elle est coupée. Sans cela, mesuré : 3,70 à 4,20 s après une
        /// coupure à la première balle, pour 4 s exigées.
        /// </summary>
        [Theory]
        [InlineData(1, 0f, 6f, 1UL)]
        [InlineData(1, 3f, 5f, 2UL)]
        [InlineData(1, -4f, 8f, 3UL)]
        [InlineData(1, 1f, 10f, 4UL)]
        [InlineData(1, 0f, 4.5f, 5UL)]
        [InlineData(2, 0f, 6f, 1UL)]
        [InlineData(2, 3f, 5f, 2UL)]
        [InlineData(2, -4f, 8f, 3UL)]
        [InlineData(2, 1f, 10f, 4UL)]
        [InlineData(2, 0f, 4.5f, 5UL)]
        public void A_burst_cut_by_a_lost_target_still_waits_its_cooldown_then_a_full_aim(int cutAfter, float x, float z, ulong seed)
        {
            // balance/robots.json : Soldat, rafales de 3 balles, shot_cooldown_s 3,0 et aim_time_s 1,0.
            const float CooldownSeconds = 3.0f;
            const float AimSeconds = 1.0f;
            RobotWorld world = new RobotWorld(seed: seed).Player("p1", 0f, 0f);
            Robot soldier = world.Arrived(RobotType.Soldier, x, z);
            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count >= cutAfter, 20f);
            int lastShot = world.Ticks;

            world.Player("p1", 0f, 0f, standing: false);
            world.Tick();
            Assert.Equal(cutAfter, world.Of(RobotEventKind.Fired).Count);
            Assert.False(soldier.HasAttackToken);
            world.Player("p1", 0f, 0f);
            world.TickUntil(() => world.Of(RobotEventKind.Fired).Count > cutAfter, 20f);

            Assert.True(
                world.Ticks - lastShot >= RobotWorld.Steps(CooldownSeconds + AimSeconds),
                $"coupée après la balle {cutAfter} : tir suivant {(world.Ticks - lastShot) * RobotWorld.Dt:F2} s après la dernière");
        }
    }
}
