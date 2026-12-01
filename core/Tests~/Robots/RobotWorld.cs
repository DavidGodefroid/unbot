using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Robots
{
    /// <summary>Banc d'essai des robots : vraie configuration de balance/, monde synthétique,
    /// pas fixe de 1/30 s. Par défaut le monde est un sol nu de 60 × 60 m, sans couverture.</summary>
    internal sealed class RobotWorld
    {
        public const float Dt = 1f / 30f;

        public static readonly RobotsConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory).Robots;

        private uint _nextId = 1;

        public RobotWorld(FakeWorldGeometry? geometry = null, ulong seed = 1, RobotSystemOptions? options = null)
        {
            Geometry = geometry ?? new FakeWorldGeometry(-30f, -30f, 30f, 30f);
            Random = new SeededRandom(seed);
            System = new RobotSystem(Config, Events, options);
        }

        public FakeWorldGeometry Geometry { get; }

        public SeededRandom Random { get; }

        public List<RobotEvent> Events { get; } = new List<RobotEvent>();

        public List<RobotPlayerView> Players { get; } = new List<RobotPlayerView>();

        public RobotSystem System { get; }

        public int Threat { get; set; } = 1;

        /// <summary>Nombre de pas simulés depuis le début.</summary>
        public int Ticks { get; private set; }

        /// <summary>Appelé après chaque pas.</summary>
        public Action? AfterTick { get; set; }

        public static int Steps(float seconds)
        {
            return (int)MathF.Round(seconds / Dt);
        }

        /// <summary>Ajoute un joueur, ou le déplace s'il existe. Caméra à 1,6 m par défaut.</summary>
        public RobotWorld Player(string id, float x, float z, bool standing = true, float y = 1.6f)
        {
            var view = new RobotPlayerView(id, new Vector3(x, y, z), standing);
            int index = Players.FindIndex(p => p.PlayerId == id);
            if (index < 0)
            {
                Players.Add(view);
            }
            else
            {
                Players[index] = view;
            }

            return this;
        }

        public Robot Spawn(RobotType type, float x, float z)
        {
            return System.Spawn(_nextId++, type, new Vector3(x, 0f, z));
        }

        /// <summary>Fait apparaître un robot et le simule jusqu'à la fin de son Arrivée.</summary>
        public Robot Arrived(RobotType type, float x, float z)
        {
            Robot robot = Spawn(type, x, z);
            TickUntil(() => robot.State != RobotState.Arriving);
            return robot;
        }

        public void Tick(int count = 1)
        {
            for (int n = 0; n < count; n++)
            {
                System.Tick(Dt, Geometry, Players, Threat, Random);
                Ticks++;
                AfterTick?.Invoke();
            }
        }

        /// <summary>Simule jusqu'à ce que la condition soit vraie et rend le nombre de pas faits.</summary>
        public int TickUntil(Func<bool> condition, float maxSeconds = 60f)
        {
            int count = 0;
            while (!condition())
            {
                Assert.True(count < Steps(maxSeconds), $"Condition jamais atteinte en {maxSeconds} s.");
                Tick();
                count++;
            }

            return count;
        }

        public int TickUntil(Robot robot, RobotState state, float maxSeconds = 60f)
        {
            return TickUntil(() => robot.State == state, maxSeconds);
        }

        public List<RobotEvent> Of(RobotEventKind kind)
        {
            return Events.Where(e => e.Kind == kind).ToList();
        }

        public bool LineClear(Robot robot, string playerId)
        {
            return Geometry.IsLineClear(robot.Muzzle, Players.Find(p => p.PlayerId == playerId).CameraPosition);
        }
    }
}
