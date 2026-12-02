using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Spawning;

namespace Game.Core.Simulation
{
    /// <content>Placement du groupe par l'hôte (annexe D, « Cycle de vie d'un match d'escouade », étape 3).</content>
    public sealed partial class SquadHostSimulation
    {
        private readonly List<Vector3> _cameras = new List<Vector3>();
        private readonly List<EncounterRobot> _missing = new List<EncounterRobot>();
        private readonly List<EncounterRobot> _unplaced = new List<EncounterRobot>();
        private readonly List<RobotPlacement> _placements = new List<RobotPlacement>();
        private readonly SpawnPlacerScratch _scratch = new SpawnPlacerScratch();

        /// <summary>Place les robots du groupe pas encore placés, autour des caméras debout (l'hôte d'abord),
        /// dans la limite de <c>max_robots_on_screen</c>. Un robot sans point valide n'est pas réessayé : le
        /// serveur le retire du groupe (ADR 0008, point 4).</summary>
        partial void Place(WaveStateMessage wave)
        {
            int room = _config.Safety.MaxRobotsOnScreen - Robots.Robots.Count;
            _missing.Clear();
            for (int n = 0; n < wave.Spawns.Count && _missing.Count < room; n++)
            {
                RobotSpawnData spawn = wave.Spawns[n];
                bool dead = _health.TryGetValue(spawn.RobotId, out int health) && health == 0;
                if (!dead && !_placed.Contains(spawn.RobotId) && Robots.Find(spawn.RobotId) == null)
                {
                    _missing.Add(new EncounterRobot { RobotId = spawn.RobotId, Type = spawn.Type });
                }
            }

            _cameras.Clear();
            for (int n = 0; n < _players.Count; n++)
            {
                if (_players[n].Standing)
                {
                    _cameras.Add(_players[n].CameraPosition);
                }
            }

            if (_missing.Count == 0 || _cameras.Count == 0)
            {
                return;
            }

            _placements.Clear();
            _unplaced.Clear();
            SpawnPlacer.Place(_config, _missing, _cameras, _geometry, _random, _placements, _unplaced, SpawnPlacer.DefaultMaxCandidates, _scratch);
            var report = new RobotPlacementData[_placements.Count];
            for (int n = 0; n < _placements.Count; n++)
            {
                RobotPlacement placement = _placements[n];
                Robot robot = Robots.Spawn(placement.RobotId, placement.Type, placement.Position);
                report[n] = new RobotPlacementData { RobotId = robot.Id, Position = robot.Position };
            }

            for (int n = 0; n < _missing.Count; n++)
            {
                _placed.Add(_missing[n].RobotId);
            }

            Placement = new PlacementReportMessage { Robots = report };
        }
    }
}
