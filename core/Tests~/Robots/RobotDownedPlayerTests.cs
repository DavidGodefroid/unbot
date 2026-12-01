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
    }
}
