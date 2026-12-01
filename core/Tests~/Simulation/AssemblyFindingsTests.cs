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
    /// Défauts de raccord trouvés en assemblant les composants de <c>Game.Core</c>. Chaque test montre
    /// le comportement actuel d'un composant et le contournement fait dans <c>Simulation/</c> ; si le
    /// composant est corrigé, le test échoue et le contournement peut être retiré.
    /// </summary>
    public class AssemblyFindingsTests
    {
        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        [Fact]
        public void Player_combat_state_always_credits_experience_so_the_simulation_keeps_its_own_ledger()
        {
            // PlayerCombatState.RobotDestroyed crédite l'expérience à chaque robot détruit, sans moyen de
            // dire « rencontre hors connexion » ni de recevoir le total du serveur.
            var state = new PlayerCombatState(Config, inSquad: false);
            state.RobotDestroyed(RobotType.Scout);
            Assert.Equal(10, state.Progression.TotalXp);

            // La simulation ignore donc cette progression interne : hors connexion, rien n'est crédité.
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
