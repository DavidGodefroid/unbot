using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.App
{
    /// <summary>
    /// La géométrie AR d'un téléphone vue dans le repère de l'escouade : ce que demande
    /// <c>SquadHostSimulation</c> (ADR 0014, point 4). Après une migration, le repère local du nouvel
    /// hôte n'est pas celui de l'escouade : chaque requête est convertie par la colocalisation
    /// (<see cref="IColocalizationProvider"/>, une rotation autour de Y et une translation). Chez
    /// l'hôte d'origine, la conversion est l'identité.
    /// </summary>
    public sealed class FrameGeometry : IWorldGeometry
    {
        private readonly IWorldGeometry _local;
        private readonly IColocalizationProvider _frame;
        private readonly List<Vector3> _buffer = new List<Vector3>();

        /// <param name="local">Géométrie dans le repère local.</param>
        /// <param name="frame">Repère local vers repère de l'escouade.</param>
        public FrameGeometry(IWorldGeometry local, IColocalizationProvider frame)
        {
            _local = local ?? throw new ArgumentNullException(nameof(local));
            _frame = frame ?? throw new ArgumentNullException(nameof(frame));
        }

        public float PlayableArea => _local.PlayableArea;

        public float DetectedFloorArea => _local.DetectedFloorArea;

        public float NavCellSize => _local.NavCellSize;

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
        {
            Vector3 from = _frame.SquadToLocal(origin);
            bool found = _local.Raycast(from, _frame.SquadToLocal(origin + direction) - from, maxDistance, out GeometryHit local);
            hit = new GeometryHit(_frame.LocalToSquad(local.Point), local.Distance);
            return found;
        }

        public bool IsLineClear(Vector3 a, Vector3 b) => _local.IsLineClear(_frame.SquadToLocal(a), _frame.SquadToLocal(b));

        public bool IsOccupied(Vector3 position) => _local.IsOccupied(_frame.SquadToLocal(position));

        public bool IsWalkable(Vector3 position) => _local.IsWalkable(_frame.SquadToLocal(position));

        public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results)
        {
            var local = new SpawnQuery(_frame.SquadToLocal(query.Around), query.MinDistance, query.MaxDistance, query.ObstacleClearance, query.PreferOutOfSight, query.MaxResults);
            return Back(_local.FindSpawnPoints(local, _buffer), results);
        }

        public int FindCoverPoints(in CoverQuery query, IList<Vector3> results)
        {
            var local = new CoverQuery(_frame.SquadToLocal(query.Around), query.Radius, _frame.SquadToLocal(query.Threat), query.ProbeHeight, query.MaxResults);
            return Back(_local.FindCoverPoints(local, _buffer), results);
        }

        private int Back(int count, IList<Vector3> results)
        {
            for (int i = 0; i < count && i < _buffer.Count; i++)
            {
                results.Add(_frame.LocalToSquad(_buffer[i]));
            }

            _buffer.Clear();
            return count;
        }
    }
}
