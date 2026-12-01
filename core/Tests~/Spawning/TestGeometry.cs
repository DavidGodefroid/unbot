using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Tests.Spawning
{
    /// <summary>Géométrie de test à réponses programmables, locale aux tests de <c>Spawning/</c>.</summary>
    internal sealed class TestGeometry : IWorldGeometry
    {
        /// <summary>Points rendus par <see cref="FindSpawnPoints"/>, dans cet ordre, sans aucun filtrage.</summary>
        public List<Vector3> SpawnPoints { get; } = new List<Vector3>();

        public List<SpawnQuery> Queries { get; } = new List<SpawnQuery>();

        /// <summary>Par défaut, aucune ligne n'est dégagée : tout point est hors de vue.</summary>
        public Func<Vector3, Vector3, bool> LineClear { get; set; } = (a, b) => false;

        public Func<Vector3, bool> Walkable { get; set; } = p => true;

        public Func<Vector3, bool> Occupied { get; set; } = p => false;

        public float PlayableArea { get; set; } = 30f;

        public float DetectedFloorArea => PlayableArea;

        public float NavCellSize => 0.2f;

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
        {
            hit = default;
            return false;
        }

        public bool IsLineClear(Vector3 a, Vector3 b) => LineClear(a, b);

        public bool IsOccupied(Vector3 position) => Occupied(position);

        public bool IsWalkable(Vector3 position) => Walkable(position);

        public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results)
        {
            Queries.Add(query);
            int count = Math.Min(query.MaxResults, SpawnPoints.Count);
            for (int i = 0; i < count; i++)
            {
                results.Add(SpawnPoints[i]);
            }

            return count;
        }

        public int FindCoverPoints(in CoverQuery query, IList<Vector3> results) => 0;
    }
}
