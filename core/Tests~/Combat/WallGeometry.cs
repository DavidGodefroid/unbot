using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Tests.Combat
{
    /// <summary>Géométrie de test : vide, ou un mur infini dans le plan z = <c>wallZ</c>.</summary>
    internal sealed class WallGeometry : IWorldGeometry
    {
        private readonly float? _wallZ;

        internal WallGeometry(float? wallZ = null)
        {
            _wallZ = wallZ;
        }

        public float PlayableArea => throw new NotSupportedException();

        public float DetectedFloorArea => throw new NotSupportedException();

        public float NavCellSize => throw new NotSupportedException();

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
        {
            hit = default;
            if (_wallZ == null || direction.Z == 0f)
            {
                return false;
            }

            float t = (_wallZ.Value - origin.Z) / direction.Z;
            if (t < 0f || t > maxDistance)
            {
                return false;
            }

            hit = new GeometryHit(origin + (direction * t), t);
            return true;
        }

        public bool IsLineClear(Vector3 a, Vector3 b) => throw new NotSupportedException();

        public bool IsOccupied(Vector3 position) => throw new NotSupportedException();

        public bool IsWalkable(Vector3 position) => throw new NotSupportedException();

        public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results) => throw new NotSupportedException();

        public int FindCoverPoints(in CoverQuery query, IList<Vector3> results) => throw new NotSupportedException();
    }
}
