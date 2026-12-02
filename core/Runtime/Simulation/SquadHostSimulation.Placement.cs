using System;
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
        private const float TimeEpsilon = 1e-4f;

        private readonly List<Vector3> _cameras = new List<Vector3>();
        private readonly List<EncounterRobot> _missing = new List<EncounterRobot>();
        private readonly List<EncounterRobot> _unplaced = new List<EncounterRobot>();
        private readonly List<RobotPlacement> _placements = new List<RobotPlacement>();
        private readonly SpawnPlacerScratch _scratch = new SpawnPlacerScratch();
        private double _retrySeconds = GameSimulationOptions.DefaultSpawnRetrySeconds;
        private float _retryWait;

        /// <summary>
        /// Délai, en secondes de jeu, avant de retenter les robots du groupe restés sans point valide ;
        /// même borne technique que le solo (<see cref="GameSimulationOptions.SpawnRetrySeconds"/>).
        /// Avec 2 s, cinq essais tiennent avant que le serveur retire les robots non placés (10 s, ADR 0008, point 4).
        /// </summary>
        public double PlacementRetrySeconds
        {
            get => _retrySeconds;
            set => _retrySeconds = value > 0.0 && value < float.MaxValue
                ? value
                : throw new ArgumentOutOfRangeException(nameof(value), "Le délai entre deux placements doit être positif et fini.");
        }

        /// <summary>Place les robots du groupe pas encore apparus, dans la limite de <c>max_robots_on_screen</c>,
        /// avec les règles du solo (<see cref="SpawnPlacer"/>) : caméras courantes de tous les joueurs connectés et
        /// en vie, debout ou accroupis (l'hôte d'abord), sans chevaucher les robots déjà là. Ceux qui n'ont pas de
        /// point valide sont retentés après <see cref="PlacementRetrySeconds"/> ; chaque lot placé part dans son
        /// propre rapport. Le serveur retire ceux qui restent non placés (ADR 0008, point 4).</summary>
        partial void Place(WaveStateMessage wave, float dt)
        {
            _retryWait -= dt;
            if (_retryWait > TimeEpsilon)
            {
                return;
            }

            _retryWait = 0f;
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
            for (int n = 0; n < Robots.Robots.Count; n++)
            {
                Robot robot = Robots.Robots[n];
                _placements.Add(new RobotPlacement(robot.Id, robot.Type, robot.Position));
            }

            int present = _placements.Count;
            SpawnPlacer.Place(_config, _missing, _cameras, _geometry, _random, _placements, _unplaced, SpawnPlacer.DefaultMaxCandidates, _scratch);
            if (_unplaced.Count > 0)
            {
                _retryWait = (float)_retrySeconds;
            }

            if (_placements.Count == present)
            {
                return;
            }

            var report = new RobotPlacementData[_placements.Count - present];
            for (int n = present; n < _placements.Count; n++)
            {
                RobotPlacement placement = _placements[n];
                Robot robot = Robots.Spawn(placement.RobotId, placement.Type, placement.Position);
                _placed.Add(robot.Id);
                report[n - present] = new RobotPlacementData { RobotId = robot.Id, Position = robot.Position };
            }

            Placement = new PlacementReportMessage { Robots = report };
        }
    }
}
