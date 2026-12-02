using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;

namespace Game.Net.Tests.Squad
{
    /// <summary>
    /// Le lieu commun du banc, exprimé dans le repère de l'escouade : une cour de 14 × 10 m entre
    /// quatre murs, coupée par un muret de 1,1 m derrière lequel l'escouade se tient. Debout (yeux à
    /// 1,6 m), un joueur voit par-dessus et peut être visé ; accroupi (0,9 m), il est à couvert des
    /// robots qui sont de l'autre côté.
    /// </summary>
    internal static class SquadArena
    {
        public const float StandingEye = 1.6f;
        public const float CrouchedEye = 0.9f;

        /// <summary>Places des quatre joueurs (pieds), derrière le muret.</summary>
        public static readonly Vector3[] Homes =
        {
            new Vector3(-0.5f, 0, -3.2f), new Vector3(1.5f, 0, -3.2f), new Vector3(-2.5f, 0, -3.2f), new Vector3(3.2f, 0, -3.0f),
        };

        /// <summary>Colocalisation simulée : du repère local de chaque téléphone vers celui de
        /// l'escouade. Celui de l'hôte d'origine est l'identité (section 5).</summary>
        public static readonly SquadTransform[] LocalToSquad =
        {
            SquadTransform.Identity,
            new SquadTransform(0.52f, new Vector3(2.0f, 0, -1.0f)),
            new SquadTransform(-1.31f, new Vector3(-3.5f, 0, 4.0f)),
            new SquadTransform(2.79f, new Vector3(0.7f, 0, 6.5f)),
        };

        /// <summary>Place à découvert devant le muret, celle du joueur imprudent : un coéquipier resté derrière le
        /// muret est à moins de 2 m de lui (rayon de relève).</summary>
        public static readonly Vector3 Open = new Vector3(0.5f, 0, -1.3f);

        public static FakeWorldGeometry Build()
        {
            var yard = new FakeWorldGeometry(-7f, -4f, 7f, 6f);
            yard.AddWalls(2.5f);
            yard.AddBox(new Vector3(-6f, 0, -2.2f), new Vector3(6f, 1.1f, -2.0f));
            yard.PlayerPosition = new Vector3(Homes[0].X, StandingEye, Homes[0].Z);
            return yard;
        }
    }

    /// <summary>
    /// La géométrie commune vue depuis le repère local d'un téléphone : ce que la grille
    /// d'occupation de ce téléphone lui donnerait. Chaque requête passe par la transformation connue
    /// (<see cref="SquadTransform"/> du produit) ; les résultats reviennent dans le repère local.
    /// </summary>
    internal sealed class LocalGeometry : IWorldGeometry
    {
        private readonly FakeWorldGeometry _squad;
        private readonly SquadTransform _toSquad;
        private readonly SquadTransform _toLocal;
        private readonly List<Vector3> _buffer = new List<Vector3>();

        public LocalGeometry(FakeWorldGeometry squad, SquadTransform localToSquad)
        {
            _squad = squad;
            _toSquad = localToSquad;
            _toLocal = localToSquad.Inverse();
        }

        public float PlayableArea => _squad.PlayableArea;

        public float DetectedFloorArea => _squad.DetectedFloorArea;

        public float NavCellSize => _squad.NavCellSize;

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
        {
            bool found = _squad.Raycast(_toSquad.Apply(origin), _toSquad.ApplyDirection(direction), maxDistance, out GeometryHit squad);
            hit = new GeometryHit(_toLocal.Apply(squad.Point), squad.Distance);
            return found;
        }

        public bool IsLineClear(Vector3 a, Vector3 b) => _squad.IsLineClear(_toSquad.Apply(a), _toSquad.Apply(b));

        public bool IsOccupied(Vector3 position) => _squad.IsOccupied(_toSquad.Apply(position));

        public bool IsWalkable(Vector3 position) => _squad.IsWalkable(_toSquad.Apply(position));

        public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results)
        {
            var squad = new SpawnQuery(_toSquad.Apply(query.Around), query.MinDistance, query.MaxDistance, query.ObstacleClearance, query.PreferOutOfSight, query.MaxResults);
            return Back(_squad.FindSpawnPoints(squad, _buffer), results);
        }

        public int FindCoverPoints(in CoverQuery query, IList<Vector3> results)
        {
            var squad = new CoverQuery(_toSquad.Apply(query.Around), query.Radius, _toSquad.Apply(query.Threat), query.ProbeHeight, query.MaxResults);
            return Back(_squad.FindCoverPoints(squad, _buffer), results);
        }

        private int Back(int count, IList<Vector3> results)
        {
            for (int i = 0; i < count; i++)
            {
                results.Add(_toLocal.Apply(_buffer[i]));
            }

            _buffer.Clear();
            return count;
        }
    }
}
