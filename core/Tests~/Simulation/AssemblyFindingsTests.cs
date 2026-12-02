using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Player;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Spawning;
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
        public void A_flying_robot_has_one_position_convention_shared_by_shots_muzzle_and_spawn()
        {
            // Corrigé dans Robots/ et Combat/ : Robot.Position est le centre du corps d'un robot volant
            // (RobotBody), et ShotTarget.FromRobot en déduit la base du cylindre.
            RobotConfig scout = Config.Robots[RobotType.Scout];
            var robots = new RobotSystem(Config.Robots, new List<RobotEvent>());
            Robot robot = robots.Spawn(1, RobotType.Scout, new Vector3(0f, 2f, 5f));
            var geometry = new FakeWorldGeometry(-10f, -10f, 10f, 10f);
            var targets = new List<ShotTarget> { ShotTarget.FromRobot(robot, true) };
            WeaponConfig pistol = Config.Weapons[WeaponId.Pistol];
            ShotResult At(float height) => ShotResolver.Resolve(
                geometry, new Vector3(0f, height, 0f), Vector3.UnitZ, 50f, targets, Config.Weapons, pistol);

            // Corps de 0,4 m de haut centré à 2 m : touché à 1,9 m et à 2,1 m, pas à 1,75 ni à 2,25 m.
            Assert.Equal(ShotHitKind.Robot, At(1.9f).Kind);
            Assert.Equal(ShotHitKind.Robot, At(2.1f).Kind);
            Assert.NotEqual(ShotHitKind.Robot, At(1.75f).Kind);
            Assert.NotEqual(ShotHitKind.Robot, At(2.25f).Kind);
            Assert.True(At(2f).WeakPoint);

            // Le canon est à 0,2 m de la base, donc au centre : là où SpawnPlacer juge « hors de vue ».
            Assert.Equal(robot.Position, robot.Muzzle);
            Assert.Equal(scout.BodyHeightMeters / 2f, RobotBody.TopOf(scout, robot.Position).Y - robot.Muzzle.Y, 5);

            // Un Éclaireur placé « hors de vue » derrière un mur de 3 m l'est encore une fois apparu : même canon.
            var room = new FakeWorldGeometry(-6f, -6f, 6f, 6f);
            room.AddBox(new Vector3(-6f, 0f, 2f), new Vector3(4f, 3f, 2.2f));
            room.PlayerPosition = new Vector3(0f, 1.6f, -2f);
            var placed = new List<RobotPlacement>();
            SpawnPlacer.Place(
                Config, new[] { new EncounterRobot { RobotId = 2, Type = RobotType.Scout } }, new[] { room.PlayerPosition }, room, new SeededRandom(5), placed, new List<EncounterRobot>());
            Robot hidden = robots.Spawn(2, RobotType.Scout, Assert.Single(placed).Position);
            Assert.Equal(placed[0].Position, hidden.Position);
            Assert.False(room.IsLineClear(hidden.Muzzle, room.PlayerPosition));
            Assert.False(room.IsLineClear(RobotBody.TopOf(scout, hidden.Position), room.PlayerPosition));

            // Plus aucune correction recopiée : le joueur simulé détruit un Éclaireur en visant son point faible.
            var world = new SimWorld(SimWorld.OpenRoom());
            world.Backend.QueueEncounter(new[] { RobotType.Scout });
            Assert.True(world.PlayUntil(() => world.Count(GameEventKind.RobotDestroyed) == 1, 30));
            Assert.Contains(world.Of(GameEventKind.RobotHit), hit => hit.Flag);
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
