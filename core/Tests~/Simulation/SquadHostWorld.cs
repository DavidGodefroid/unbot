using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;

namespace Game.Core.Tests.Squad
{
    /// <summary>Banc de la simulation de l'hôte : vraie configuration, sol nu de 40 × 40 m, quatre
    /// sièges connectés et en vie, l'hôte au siège 1. Garde tout ce que l'hôte produit, pas par pas.</summary>
    internal sealed class SquadHostWorld
    {
        public const float Dt = 1f / 30f;

        public static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        public SquadHostWorld(uint hostSeat = 1, ulong seed = 7, FakeWorldGeometry? geometry = null)
        {
            Geometry = geometry ?? new FakeWorldGeometry(-20f, -20f, 20f, 20f);
            Sim = new SquadHostSimulation(Config, Geometry, hostSeat, seed);
            for (uint seat = 1; seat <= 4; seat++)
            {
                Seats.Add(new SquadSeatState(seat, "user" + seat, true, PlayerStatus.Alive, new Vector3((seat - 1) * 1.5f, 1.6f, 0f)));
            }
        }

        public FakeWorldGeometry Geometry { get; }

        public SquadHostSimulation Sim { get; }

        public List<SquadSeatState> Seats { get; } = new List<SquadSeatState>();

        /// <summary>Tirs émis depuis le début, avec le pas de l'hôte où ils sont partis.</summary>
        public List<(uint Tick, RobotFireIntentMessage Intent)> Intents { get; } = new List<(uint, RobotFireIntentMessage)>();

        public List<PlacementReportMessage> Placements { get; } = new List<PlacementReportMessage>();

        public Action? AfterStep { get; set; }

        public static WaveStateMessage Wave(uint wave, MatchPhase phase, uint threat, params RobotType[] types)
        {
            return new WaveStateMessage
            {
                Wave = wave,
                Phase = phase,
                ThreatLevel = threat,
                Spawns = types.Select((t, n) => new RobotSpawnData { RobotId = (uint)(n + 1), Type = t }).ToArray(),
            };
        }

        public void Set(uint seat, bool connected = true, PlayerStatus status = PlayerStatus.Alive)
        {
            SquadSeatState old = Seats[(int)seat - 1];
            Seats[(int)seat - 1] = new SquadSeatState(seat, old.UserId, connected, status, old.CameraPosition);
        }

        public void Step(int count = 1)
        {
            for (int n = 0; n < count; n++)
            {
                Sim.Step(Dt, Seats);
                Intents.AddRange(Sim.FireIntents.Select(i => (Sim.Tick, i)));
                if (Sim.Placement != null)
                {
                    Placements.Add(Sim.Placement);
                }

                AfterStep?.Invoke();
            }
        }

        public static int Steps(float seconds) => (int)MathF.Round(seconds / Dt);

        /// <summary>Copie des poses du dernier pas, comme le serveur les rend dans <c>HostMigration</c> :
        /// cible par siège seulement.</summary>
        public RobotSnapshotMessage Snapshot()
        {
            return new RobotSnapshotMessage
            {
                Tick = Sim.Tick,
                Robots = Sim.Poses.Select(p => new RobotPoseData
                {
                    RobotId = p.RobotId,
                    Position = p.Position,
                    Yaw = p.Yaw,
                    State = p.State,
                    TargetSeat = p.TargetSeat,
                    AimProgress = p.AimProgress,
                }).ToArray(),
            };
        }

        public string Trace() => string.Join(";", Sim.Poses.Select(p => $"{p.RobotId}:{p.Position}:{p.Yaw}:{p.State}:{p.TargetSeat}:{p.AimProgress}"));
    }
}
