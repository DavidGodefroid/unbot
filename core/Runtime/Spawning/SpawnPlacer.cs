using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Spawning
{
    /// <summary>Position d'apparition retenue pour un robot.</summary>
    public readonly struct RobotPlacement
    {
        public RobotPlacement(uint robotId, RobotType type, Vector3 position)
        {
            RobotId = robotId;
            Type = type;
            Position = position;
        }

        public uint RobotId { get; }

        public RobotType Type { get; }

        /// <summary>Point au sol, ou position en vol pour un robot volant.</summary>
        public Vector3 Position { get; }
    }

    /// <summary>
    /// Place les robots d'un groupe (section 4, « IA des robots », et annexe E, « Point d'apparition »).
    /// S'il manque des points valides, il place moins de robots plutôt que d'en placer un mal.
    /// </summary>
    /// <remarks>
    /// Les candidats viennent de <see cref="IWorldGeometry.FindSpawnPoints"/> (distance minimale et
    /// dégagement de la configuration, hors de vue d'abord), puis chacun est revérifié ici :
    /// case praticable, distance horizontale minimale à la caméra, et, s'il est visible de la caméra
    /// (ligne dégagée depuis la hauteur du canon, ou depuis la position de vol), distance strictement
    /// supérieure à la distance minimale d'un point visible. Deux robots ne se chevauchent pas : leurs
    /// points sont écartés d'au moins la somme de leurs rayons. Chaque robot, dans l'ordre du groupe,
    /// prend le premier candidat caché valide, sinon le premier visible valide.
    /// Un <see cref="IRandom.NextFloat"/> est tiré par robot volant, pour sa hauteur de vol.
    /// La recherche n'a pas de distance maximale : la spec n'en donne pas. Tous les points de la
    /// géométrie sont demandés : les plus proches sont souvent voisins (donc en chevauchement) ou
    /// visibles de trop près, et une liste tronquée ferait manquer les points valides plus lointains.
    /// </remarks>
    public static class SpawnPlacer
    {

        /// <summary>Remplit <paramref name="placed"/> et <paramref name="unplaced"/> ; tout robot du groupe finit dans l'une des deux listes.</summary>
        public static void Place(
            BalanceConfig config,
            IReadOnlyList<EncounterRobot> robots,
            Vector3 cameraPosition,
            IWorldGeometry geometry,
            IRandom random,
            IList<RobotPlacement> placed,
            IList<EncounterRobot> unplaced)
        {
            _ = config ?? throw new ArgumentNullException(nameof(config));
            _ = robots ?? throw new ArgumentNullException(nameof(robots));
            _ = geometry ?? throw new ArgumentNullException(nameof(geometry));
            _ = random ?? throw new ArgumentNullException(nameof(random));
            _ = placed ?? throw new ArgumentNullException(nameof(placed));
            _ = unplaced ?? throw new ArgumentNullException(nameof(unplaced));

            SpawnConfig spawn = config.Spawn;
            var candidates = new List<Vector3>();
            var query = new SpawnQuery(
                cameraPosition,
                spawn.SpawnMinDistanceMeters,
                float.MaxValue,
                spawn.SpawnObstacleClearanceMeters,
                preferOutOfSight: true,
                maxResults: int.MaxValue);
            geometry.FindSpawnPoints(in query, candidates);

            int firstPlaced = placed.Count;
            for (int r = 0; r < robots.Count; r++)
            {
                RobotConfig robot = config.Robots[robots[r].Type];
                FloatRange? flight = robot.Flies ? robot.FlightHeightMeters : null;
                float height = flight == null ? 0f : flight.Min + (random.NextFloat() * (flight.Max - flight.Min));
                float probeHeight = flight == null ? robot.MuzzleHeightMeters : height;

                int chosen = -1;
                for (int c = 0; c < candidates.Count; c++)
                {
                    Vector3 point = candidates[c];
                    float distance = HorizontalDistance(point, cameraPosition);
                    if (distance < spawn.SpawnMinDistanceMeters
                        || !geometry.IsWalkable(point)
                        || (flight != null && geometry.IsOccupied(point + new Vector3(0f, height, 0f)))
                        || Overlaps(config, robot, point, placed, firstPlaced))
                    {
                        continue;
                    }

                    if (!geometry.IsLineClear(point + new Vector3(0f, probeHeight, 0f), cameraPosition))
                    {
                        chosen = c;
                        break;
                    }

                    if (chosen < 0 && distance > spawn.SpawnMinDistanceIfVisibleMeters)
                    {
                        chosen = c;
                    }
                }

                if (chosen < 0)
                {
                    unplaced.Add(robots[r]);
                    continue;
                }

                placed.Add(new RobotPlacement(robots[r].RobotId, robot.Type, candidates[chosen] + new Vector3(0f, height, 0f)));
                candidates.RemoveAt(chosen);
            }
        }

        private static bool Overlaps(BalanceConfig config, RobotConfig robot, Vector3 point, IList<RobotPlacement> placed, int from)
        {
            for (int i = from; i < placed.Count; i++)
            {
                float apart = robot.BodyRadiusMeters + config.Robots[placed[i].Type].BodyRadiusMeters;
                if (HorizontalDistance(point, placed[i].Position) < apart)
                {
                    return true;
                }
            }

            return false;
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X;
            float dz = a.Z - b.Z;
            return MathF.Sqrt((dx * dx) + (dz * dz));
        }
    }
}
