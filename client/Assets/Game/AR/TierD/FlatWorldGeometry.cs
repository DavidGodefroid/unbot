using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.TierD
{
    /// <summary>
    /// <see cref="IWorldGeometry"/> du niveau D (ADR 0016, point 5) : un sol plat infini à y = 0,
    /// aucun obstacle. Le sol est la seule chose que touche un rayon ; un segment au-dessus du sol
    /// est toujours dégagé ; aucun point de couverture. La navigation est libre jusqu'à
    /// <see cref="TierDSettings.ArenaRadiusMeters"/> du joueur, qui est à l'origine. Sans Unity.
    /// <para>Points d'apparition : sur l'anneau de la requête, coupé à l'arène, répartis en
    /// spirale (angle d'or) pour que les premiers soient espacés ; l'angle de départ tourne à
    /// chaque appel, sans hasard. La distance minimale de 4 m d'un robot visible n'est pas tenue
    /// ici mais par <c>Game.Core</c> (<c>SpawnPlacer</c>, <c>spawn.min_distance_if_visible_m</c>) :
    /// au niveau D tout point est visible, et les objets demandent 3 m (ADR 0016, point 7).</para>
    /// </summary>
    public sealed class FlatWorldGeometry : IWorldGeometry
    {
        /// <summary>Marge sous le sol, en mètres, en deçà de laquelle un point est encore « sur »
        /// le sol (arrondis des positions au sol). Borne technique.</summary>
        public const float FloorTolerance = 0.01f;

        static readonly float GoldenAngle = MathF.PI * (3f - MathF.Sqrt(5f));
        readonly float _arenaRadius;
        int _queries;

        /// <param name="settings">Réglages du niveau D.</param>
        /// <param name="navCellSize">Côté d'une case de navigation, en mètres : celui de
        /// <c>WorldSettings.NavCellSize</c>, comme aux autres niveaux.</param>
        public FlatWorldGeometry(TierDSettings settings, float navCellSize)
        {
            if (!(navCellSize > 0f) || float.IsInfinity(navCellSize))
            {
                throw new ArgumentOutOfRangeException(nameof(navCellSize));
            }

            TierDSettings valid = settings.ValidatedCopy();
            _arenaRadius = valid.ArenaRadiusMeters;
            PlayableArea = valid.PlayableAreaSquareMeters;
            NavCellSize = navCellSize;
        }

        /// <inheritdoc />
        /// <remarks><c>playable_area_m2</c> : fixe la taille des groupes par la règle existante.</remarks>
        public float PlayableArea { get; }

        /// <inheritdoc />
        /// <remarks>La même valeur : le scan initial se termine tout de suite.</remarks>
        public float DetectedFloorArea => PlayableArea;

        /// <inheritdoc />
        public float NavCellSize { get; }

        /// <inheritdoc />
        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
        {
            hit = default;
            if (origin.Y < -FloorTolerance)
            {
                hit = new GeometryHit(origin, 0f);
                return true;
            }

            if (!(direction.Y < 0f))
            {
                return false;
            }

            float distance = MathF.Max(0f, origin.Y) / -direction.Y;
            if (!(distance <= maxDistance))
            {
                return false;
            }

            Vector3 point = origin + (direction * distance);
            hit = new GeometryHit(new Vector3(point.X, 0f, point.Z), distance);
            return true;
        }

        /// <inheritdoc />
        /// <remarks>Un segment dont les deux bouts sont au-dessus du sol y reste tout entier.</remarks>
        public bool IsLineClear(Vector3 a, Vector3 b) => !IsOccupied(a) && !IsOccupied(b);

        /// <inheritdoc />
        /// <remarks>Seul le dessous du sol est occupé.</remarks>
        public bool IsOccupied(Vector3 position) => !(position.Y >= -FloorTolerance);

        /// <inheritdoc />
        public bool IsWalkable(Vector3 position) =>
            (position.X * position.X) + (position.Z * position.Z) <= _arenaRadius * _arenaRadius;

        /// <inheritdoc />
        public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results)
        {
            float inner = MathF.Max(0f, query.MinDistance);
            float outer = query.MaxDistance;
            int count = query.MaxResults;
            if (!(inner <= outer) || count <= 0)
            {
                return 0;
            }

            float start = GoldenAngle * _queries++;
            float inner2 = inner * inner;
            float span = (outer * outer) - inner2;
            int added = 0;
            for (int k = 0; k < count; k++)
            {
                float radius = MathF.Sqrt(inner2 + (span * (k + 0.5f) / count));
                float angle = start + (GoldenAngle * k);
                var point = new Vector3(query.Around.X + (radius * MathF.Sin(angle)), 0f, query.Around.Z + (radius * MathF.Cos(angle)));
                if (IsWalkable(point))
                {
                    results.Add(point);
                    added++;
                }
            }

            return added;
        }

        /// <inheritdoc />
        /// <remarks>Aucun obstacle, donc aucune couverture.</remarks>
        public int FindCoverPoints(in CoverQuery query, IList<Vector3> results) => 0;
    }
}
