using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;

namespace Game.Core.Tests.GameLoop
{
    /// <content>Gestes de combat faits à la main par les tests : viser, tirer, attendre un groupe.</content>
    internal sealed partial class SimWorld
    {
        /// <summary>Pièce carrée de 9 × 9 m sans mur ni meuble (81 m², règle d'intérieur) : aucun
        /// couvert, les robots apparaissent en vue à plus de 4 m. Joueur au centre.</summary>
        public static FakeWorldGeometry OpenRoom()
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f);
            room.PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f);
            return room;
        }

        /// <summary>Passe le scan et attend que le premier groupe soit là.</summary>
        public void StartFirstGroup()
        {
            StepUntil(() => Sim.EncounterPhase == EncounterPhase.Active, 5);
        }

        public Robot? Robot(uint id)
        {
            foreach (Robot robot in Sim.Robots)
            {
                if (robot.Id == id)
                {
                    return robot;
                }
            }

            return null;
        }

        /// <summary>Point visé : point faible, ou centre du corps. Un robot volant est centré sur sa position.</summary>
        public static Vector3 AimPoint(Robot robot, bool weakPoint)
        {
            float half = robot.Config.BodyHeightMeters / 2f;
            Vector3 feet = robot.Config.Flies ? robot.Position - new Vector3(0f, half, 0f) : robot.Position;
            return feet + new Vector3(0f, weakPoint ? robot.Config.WeakPointHeightMeters : half, 0f);
        }

        /// <summary>Vise le robot et presse la détente un pas sur deux jusqu'au premier tir parti.
        /// Rend l'événement du tir, ou <c>null</c> si rien n'est parti en 5 s.</summary>
        public GameEvent? ShootAt(uint robotId, bool weakPoint)
        {
            for (int i = 0; i < Steps(5); i++)
            {
                Robot? robot = Robot(robotId);
                if (robot == null)
                {
                    return null;
                }

                Pose.LookAt(AimPoint(robot, weakPoint));
                int before = Log.Count;
                Step(new PlayerInput(triggerHeld: i % 2 == 0, triggerPressed: i % 2 == 0));
                int shot = Log.FindIndex(before, e => e.Kind == GameEventKind.PlayerShot);
                if (shot >= 0)
                {
                    return Log[shot];
                }
            }

            return null;
        }

        /// <summary>Tire sur le robot jusqu'à sa destruction ; rend faux s'il vit encore après 30 s.</summary>
        public bool Kill(uint robotId, bool weakPoint = true)
        {
            for (int i = 0; i < 100; i++)
            {
                Robot? robot = Robot(robotId);
                if (robot == null || robot.State == RobotState.Destroyed)
                {
                    return true;
                }

                ShootAt(robotId, weakPoint);
            }

            return false;
        }
    }
}
