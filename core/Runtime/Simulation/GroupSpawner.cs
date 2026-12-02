using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Spawning;

namespace Game.Core.Simulation
{
    /// <summary>
    /// Fait apparaître les robots d'une rencontre : placement par <see cref="SpawnPlacer"/>, puis
    /// <see cref="RobotSystem.Spawn"/>. Jamais plus de robots que le plafond d'affichage
    /// (<c>max_robots_on_screen</c>), quoi qu'envoie le serveur : les robots en trop, ceux qui n'ont
    /// pas de point valide et ceux dont l'identifiant est déjà pris comptent comme non placés.
    /// </summary>
    internal sealed class GroupSpawner
    {
        private readonly BalanceConfig _config;
        private readonly List<RobotPlacement> _placements = new List<RobotPlacement>();
        private readonly List<EncounterRobot> _unplaced = new List<EncounterRobot>();
        private readonly List<EncounterRobot> _capped = new List<EncounterRobot>();
        private readonly List<Vector3> _cameras = new List<Vector3> { default };
        private readonly SpawnPlacerScratch _scratch = new SpawnPlacerScratch();

        public GroupSpawner(BalanceConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        /// <summary>Place le groupe autour de la caméra du joueur et rend le nombre de robots apparus.</summary>
        /// <param name="unplaced">Robots du groupe qui ne sont pas apparus.</param>
        public int Spawn(
            IReadOnlyList<EncounterRobot> group, Vector3 camera, IWorldGeometry geometry, IRandom random, RobotSystem robots, out int unplaced)
        {
            int max = _config.Safety.MaxRobotsOnScreen;
            unplaced = Math.Max(0, group.Count - max);
            if (unplaced > 0)
            {
                _capped.Clear();
                for (int i = 0; i < max; i++)
                {
                    _capped.Add(group[i]);
                }

                group = _capped;
            }

            _placements.Clear();
            _unplaced.Clear();
            _cameras[0] = camera;
            SpawnPlacer.Place(_config, group, _cameras, geometry, random, _placements, _unplaced, SpawnPlacer.DefaultMaxCandidates, _scratch);
            unplaced += _unplaced.Count;
            int placed = 0;
            for (int i = 0; i < _placements.Count; i++)
            {
                RobotPlacement placement = _placements[i];
                if (robots.Find(placement.RobotId) != null)
                {
                    unplaced++;
                    continue;
                }

                robots.Spawn(placement.RobotId, placement.Type, placement.Position);
                placed++;
            }

            return placed;
        }
    }
}
