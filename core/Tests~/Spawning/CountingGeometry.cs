using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Tests.Spawning
{
    /// <summary>Enveloppe une géométrie et compte les appels faits par le code testé.</summary>
    internal sealed class CountingGeometry : IWorldGeometry
    {
        private readonly IWorldGeometry _inner;

        public CountingGeometry(IWorldGeometry inner)
        {
            _inner = inner;
        }

        public int LineClearCalls { get; private set; }

        public List<SpawnQuery> Queries { get; } = new List<SpawnQuery>();

        public float PlayableArea => _inner.PlayableArea;

        public float DetectedFloorArea => _inner.DetectedFloorArea;

        public float NavCellSize => _inner.NavCellSize;

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit) => _inner.Raycast(origin, direction, maxDistance, out hit);

        public bool IsLineClear(Vector3 a, Vector3 b)
        {
            LineClearCalls++;
            return _inner.IsLineClear(a, b);
        }

        public bool IsOccupied(Vector3 position) => _inner.IsOccupied(position);

        public bool IsWalkable(Vector3 position) => _inner.IsWalkable(position);

        public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results)
        {
            Queries.Add(query);
            return _inner.FindSpawnPoints(in query, results);
        }

        public int FindCoverPoints(in CoverQuery query, IList<Vector3> results) => _inner.FindCoverPoints(in query, results);
    }
}
