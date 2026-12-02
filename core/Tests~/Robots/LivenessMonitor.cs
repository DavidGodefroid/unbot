using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;

namespace Game.Core.Tests.Robots
{
    /// <summary>
    /// Invariant de vivacité des robots : tant qu'un joueur debout est atteignable, aucun robot
    /// vivant ne reste plus de <see cref="LimitSeconds"/> sans ligne dégagée ET sans se déplacer.
    /// </summary>
    /// <remarks>
    /// <para>Limite : 2 × <c>reposition.flank_after_s</c> (12 s). Un robot sans ligne attend
    /// <c>flank_after_s</c> (6 s) avant de contourner (annexe B) ; s'y ajoutent au pire la ligne
    /// perdue en Visée (0,5 s), l'interruption (0,5 s) et quelques pas d'attente du budget d'A*.
    /// Le pire mesuré sur 90 parties de 10 minutes est de 6,1 s.</para>
    /// <para>Ne comptent pas : l'Arrivée, l'explosion, et la Mise à couvert, où le robot attend son
    /// jeton « caché du joueur » (annexe B) : y rester sans ligne est la règle.</para>
    /// <para>« Atteignable » : il existe une case marchable, reliée à celle du robot, d'où la cible
    /// est à distance de tir avec une ligne dégagée depuis le canon. C'est un parcours en largeur
    /// écrit ici, indépendant des recherches de chemin du jeu. Un robot volant est toujours tenu
    /// de bouger.</para>
    /// </remarks>
    internal sealed class LivenessMonitor
    {
        /// <summary>Âge maximal, en pas, d'un calcul d'atteignabilité réutilisé alors que le joueur bouge.</summary>
        private const int RecheckSteps = 10;

        private readonly IWorldGeometry _geometry;
        private readonly RobotsConfig _config;
        private readonly float _stepSeconds;
        private readonly Dictionary<uint, Track> _tracks = new Dictionary<uint, Track>();
        private readonly Queue<(int X, int Z)> _queue = new Queue<(int X, int Z)>();
        private readonly HashSet<(int X, int Z)> _visited = new HashSet<(int X, int Z)>();

        public LivenessMonitor(IWorldGeometry geometry, RobotsConfig config, float stepSeconds)
        {
            _geometry = geometry;
            _config = config;
            _stepSeconds = stepSeconds;
            LimitSeconds = 2f * config.FlankAfterSeconds;
        }

        public float LimitSeconds { get; }

        /// <summary>Plus longue durée observée sans ligne ni déplacement, joueur atteignable.</summary>
        public float WorstSeconds { get; private set; }

        /// <summary>À appeler après chaque pas. Rend la description de la violation, ou <c>null</c>.</summary>
        public string? Observe(IReadOnlyList<Robot> robots, Vector3 camera, bool playerStanding)
        {
            string? violation = null;
            for (int n = 0; n < robots.Count; n++)
            {
                Robot robot = robots[n];
                _tracks.TryGetValue(robot.Id, out Track track);
                bool exempt = !playerStanding || robot.State == RobotState.Arriving || robot.State == RobotState.Destroyed
                    || robot.State == RobotState.InCover;
                bool idle = !exempt && track.Seen && track.Position == robot.Position && !_geometry.IsLineClear(robot.Muzzle, camera);
                bool reachable = false;
                if (idle)
                {
                    // Refait si le joueur a bougé depuis le dernier calcul, au plus toutes les RecheckSteps.
                    bool reuse = track.Checked && (track.Camera == camera || track.Age < RecheckSteps);
                    reachable = reuse ? track.Reachable : robot.Config.Flies || CanReachSight(robot, camera);
                    track = new Track(robot.Position, reuse ? track.Camera : camera, reachable ? track.Steps + 1 : 0, true, reachable, reuse ? track.Age + 1 : 0);
                }
                else
                {
                    track = new Track(robot.Position, camera, 0, false, false, 0);
                }

                _tracks[robot.Id] = track;
                float seconds = track.Steps * _stepSeconds;
                WorstSeconds = MathF.Max(WorstSeconds, seconds);
                if (seconds > LimitSeconds && violation == null)
                {
                    violation = $"robot {robot.Id} ({robot.Type}, {robot.State}) immobile et sans ligne depuis {seconds:F1} s en {robot.Position}, caméra en {camera}";
                }
            }

            return violation;
        }

        private bool CanReachSight(Robot robot, Vector3 camera)
        {
            RobotConfig config = robot.Config;
            float cell = _geometry.NavCellSize;
            float range = MathF.Min(config.CombatDistanceMeters.Max, _config.MaxEngageDistanceMeters);
            range = (config.WeaponRangeMeters is float weapon ? MathF.Min(range, weapon) : range) - (cell * 0.5f);
            float search = _config.MaxEngageDistanceMeters + range;
            var muzzle = new Vector3(0f, config.MuzzleHeightMeters, 0f);
            _queue.Clear();
            _visited.Clear();
            var start = ((int)MathF.Floor(robot.Position.X / cell), (int)MathF.Floor(robot.Position.Z / cell));
            _queue.Enqueue(start);
            _visited.Add(start);
            while (_queue.Count > 0)
            {
                (int x, int z) = _queue.Dequeue();
                var center = new Vector3((x + 0.5f) * cell, 0f, (z + 0.5f) * cell);
                float dx = center.X - camera.X;
                float dz = center.Z - camera.Z;
                float distance = MathF.Sqrt((dx * dx) + (dz * dz));
                if (distance <= range && _geometry.IsLineClear(center + muzzle, camera))
                {
                    return true;
                }

                for (int side = 0; side < 4; side++)
                {
                    var next = (x + (side == 0 ? 1 : side == 1 ? -1 : 0), z + (side == 2 ? 1 : side == 3 ? -1 : 0));
                    var nextCenter = new Vector3((next.Item1 + 0.5f) * cell, 0f, (next.Item2 + 0.5f) * cell);
                    if (Vector3.Distance(nextCenter, new Vector3(camera.X, 0f, camera.Z)) <= search
                        && _geometry.IsWalkable(nextCenter) && _visited.Add(next))
                    {
                        _queue.Enqueue(next);
                    }
                }
            }

            return false;
        }

        private readonly struct Track
        {
            public Track(Vector3 position, Vector3 camera, int steps, bool @checked, bool reachable, int age)
            {
                Position = position;
                Camera = camera;
                Steps = steps;
                Checked = @checked;
                Reachable = reachable;
                Age = age;
                Seen = true;
            }

            public Vector3 Position { get; }

            public Vector3 Camera { get; }

            public int Steps { get; }

            /// <summary>Vrai si <see cref="Reachable"/> a été calculé pour cette position et cette caméra.</summary>
            public bool Checked { get; }

            public bool Reachable { get; }

            /// <summary>Pas écoulés depuis ce calcul.</summary>
            public int Age { get; }

            public bool Seen { get; }
        }
    }
}
