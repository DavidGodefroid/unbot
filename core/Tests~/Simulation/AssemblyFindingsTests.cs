using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Player;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// Défauts de raccord trouvés en assemblant les composants de <c>Game.Core</c>. Chaque défaut est
    /// corrigé dans son composant d'origine et son contournement retiré de <c>Simulation/</c> : le test
    /// correspondant devient un test de non-régression. Ceux qui montrent encore un « comportement
    /// actuel » attendent leur tranche.
    /// </summary>
    public class AssemblyFindingsTests
    {
        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        [Fact]
        public void Player_combat_state_can_leave_experience_uncredited_so_the_simulation_keeps_no_ledger_of_its_own()
        {
            // Corrigé dans Player/ : une rencontre non créditée ne rapporte aucune expérience, et le total
            // confirmé par le serveur se pose sur la même Progression.
            var state = new PlayerCombatState(Config, inSquad: false);
            Assert.Equal(10, state.RobotDestroyed(RobotType.Scout, credited: false));
            Assert.Equal(0, state.Progression.TotalXp);
            Assert.Equal(11, state.RobotDestroyed(RobotType.Scout));
            Assert.Equal(11, state.Progression.TotalXp);
            state.Progression.SetConfirmed(900, 3);
            Assert.Equal(3, state.Progression.Level);

            // Le contournement (un second registre de progression dans Simulation/) a disparu.
            Assert.Null(typeof(GameSimulation).Assembly.GetType("Game.Core.Simulation.ProgressionLedger"));
            var world = new SimWorld(SimWorld.OpenRoom(), mode: FakeBackendMode.Offline);
            world.StartFirstGroup();
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) > 0, 5);
            Assert.True(world.Kill(world.Sim.Robots[0].Id));
            Assert.True(world.Sim.StreakScore > 0);
            Assert.Equal(0, world.Sim.TotalXp);
        }

        [Fact]
        public void A_flying_robot_is_centred_on_its_position_but_shot_targets_expect_the_base_of_the_body()
        {
            RobotConfig scout = Config.Robots[RobotType.Scout];
            var robots = new RobotSystem(Config.Robots, new List<RobotEvent>());
            Robot robot = robots.Spawn(1, RobotType.Scout, new Vector3(0f, 2f, 5f));
            var geometry = new FakeWorldGeometry(-10f, -10f, 10f, 10f);
            var origin = new Vector3(0f, 1.9f, 0f);
            Vector3 belowCentre = Vector3.Normalize(new Vector3(0f, 1.9f, 5f) - origin);

            // Robot.Position est le centre de l'Éclaireur ; ShotTarget.Position est la base du cylindre.
            // Passer la position telle quelle décale le corps d'une demi-hauteur vers le haut : un tir
            // 10 cm sous le centre, en plein corps, passe dessous.
            var naive = new List<ShotTarget> { ShotTarget.FromRobot(1, robot.Position, scout, true) };
            ShotResult missed = ShotResolver.Resolve(geometry, origin, belowCentre, 50f, naive, Config.Weapons, Config.Weapons[WeaponId.Pistol]);
            Assert.NotEqual(ShotHitKind.Robot, missed.Kind);

            // La simulation descend la base d'une demi-hauteur : le même tir touche.
            Vector3 feet = robot.Position - new Vector3(0f, scout.BodyHeightMeters / 2f, 0f);
            var fixedUp = new List<ShotTarget> { ShotTarget.FromRobot(1, feet, scout, true) };
            ShotResult hit = ShotResolver.Resolve(geometry, origin, belowCentre, 50f, fixedUp, Config.Weapons, Config.Weapons[WeaponId.Pistol]);
            Assert.Equal(ShotHitKind.Robot, hit.Kind);

            // Même écart pour le canon : Robot.Muzzle le met au sommet du corps (centre + 0,2 m), alors
            // que SpawnPlacer juge la vue depuis le centre.
            Assert.Equal(scout.BodyHeightMeters / 2f, robot.Muzzle.Y - robot.Position.Y, 3);
        }

        [Fact]
        public void A_robot_system_cannot_be_emptied_so_a_player_death_replaces_it()
        {
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Brute });
            world.StartFirstGroup();
            IReadOnlyList<Robot> before = world.Sim.Robots;
            Assert.Single(before);

            Assert.True(world.StepUntil(() => world.Sim.State == GameState.Recovering, 120));

            // RobotSystem n'a ni Clear ni Remove : la liste d'avant la mort contient toujours la Brute,
            // la simulation en expose une autre, vide.
            Assert.Single(before);
            Assert.Empty(world.Sim.Robots);
            Assert.NotSame(before, world.Sim.Robots);
        }
    }
}
