using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Testing
{
    /// <content>Points d'apparition et de couverture, et les trois pièces de la spec.</content>
    public sealed partial class FakeWorldGeometry : IWorldGeometry
    {
        private ulong[] _keys = Array.Empty<ulong>();

        /// <summary>Hauteur visée au-dessus d'un point d'apparition pour décider s'il est en
        /// vue de <see cref="SpawnQuery.Around"/>.</summary>
        public float SpawnSightHeight { get; set; } = 1f;

        /// <summary>Salon de 4,8 × 5,2 m entouré de murs : canapé bas contre le mur du fond,
        /// table au centre, et bibliothèque de 2 m de haut adossée par son petit côté au mur de
        /// gauche, seule à cacher un robot d'un joueur debout. Joueur debout près du mur opposé.</summary>
        public static FakeWorldGeometry LivingRoom()
        {
            var room = new FakeWorldGeometry(-2.4f, -2.6f, 2.4f, 2.6f);
            room.AddWalls(2.5f);
            room.AddBox(new Vector3(-1f, 0f, 1.6f), new Vector3(1f, 0.8f, 2.6f));
            room.AddBox(new Vector3(-0.6f, 0f, -0.4f), new Vector3(0.6f, 0.75f, 0.4f));
            room.AddBox(new Vector3(-2.4f, 0f, 0.8f), new Vector3(-1.2f, 2f, 1.2f));
            room.PlayerPosition = new Vector3(0f, 1.6f, -2f);
            return room;
        }

        /// <summary>Rue ouverte de 8 × 24 m, sans murs, avec trois voitures garées. Joueur au
        /// milieu de la chaussée.</summary>
        public static FakeWorldGeometry Street()
        {
            var street = new FakeWorldGeometry(-4f, -12f, 4f, 12f);
            street.AddBox(new Vector3(-3.8f, 0f, -9f), new Vector3(-2f, 1.5f, -4.6f));
            street.AddBox(new Vector3(-3.8f, 0f, 2f), new Vector3(-2f, 1.5f, 6.4f));
            street.AddBox(new Vector3(2f, 0f, -3f), new Vector3(3.8f, 1.5f, 1.4f));
            street.PlayerPosition = new Vector3(0f, 1.6f, 0f);
            return street;
        }

        /// <summary>Terrain plat de 32 × 32 m sans mur ni obstacle (1 024 m², règle d'extérieur) : le monde
        /// du niveau D (ADR 0016), où aucune ligne n'est jamais coupée. Joueur au centre, à 1,4 m du sol.</summary>
        public static FakeWorldGeometry OpenField()
        {
            var field = new FakeWorldGeometry(-16f, -16f, 16f, 16f);
            field.PlayerPosition = new Vector3(0f, 1.4f, 0f);
            return field;
        }

        /// <summary>Couloir de 1,2 × 8 m entre quatre murs, sans meuble. Joueur à un bout.</summary>
        public static FakeWorldGeometry Corridor()
        {
            var corridor = new FakeWorldGeometry(-0.6f, -4f, 0.6f, 4f);
            corridor.AddWalls(2.5f);
            corridor.PlayerPosition = new Vector3(0f, 1.6f, -3.5f);
            return corridor;
        }

        /// <summary>Entoure le sol de quatre murs posés juste à l'extérieur du rectangle.</summary>
        public void AddWalls(float height, float thickness = 0.2f)
        {
            AddBox(new Vector3(_minX - thickness, 0f, _minZ - thickness), new Vector3(_minX, height, _maxZ + thickness));
            AddBox(new Vector3(_maxX, 0f, _minZ - thickness), new Vector3(_maxX + thickness, height, _maxZ + thickness));
            AddBox(new Vector3(_minX, 0f, _minZ - thickness), new Vector3(_maxX, height, _minZ));
            AddBox(new Vector3(_minX, 0f, _maxZ), new Vector3(_maxX, height, _maxZ + thickness));
        }

        /// <inheritdoc />
        /// <remarks>Case libre reliée à la case de <see cref="PlayerPosition"/> (la composante de
        /// <see cref="PlayableArea"/>), dont le centre est entre les deux distances et à
        /// <see cref="SpawnQuery.ObstacleClearance"/> au moins, à l'horizontale, de toute boîte
        /// qui mord sur la tranche de navigation (une boîte hors de cette tranche ne compte pas).
        /// Ordre : hors de vue d'abord si demandé, puis du plus proche au plus loin.</remarks>
        public int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results)
        {
            Prepare();
            Vector3 around = query.Around;
            int count = 0;
            Window(around, query.MaxDistance, out int i0, out int i1, out int j0, out int j1);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    int index = (j * _width) + i;
                    Vector3 center = CellCenter(index);
                    float distance = HorizontalDistance(center, around);
                    if (!_visited[index] || distance < query.MinDistance || distance > query.MaxDistance
                        || !HasClearance(center, query.ObstacleClearance))
                    {
                        continue;
                    }

                    bool inSight = query.PreferOutOfSight
                        && IsLineClear(around, new Vector3(center.X, SpawnSightHeight, center.Z));
                    _keys[count++] = Key(inSight, distance, index);
                }
            }

            return Emit(count, query.MaxResults, results);
        }

        /// <inheritdoc />
        /// <remarks>Case libre dans le rayon, dont une des huit voisines est touchée par une
        /// boîte qui mord sur la tranche de navigation (mur compris ; une boîte hors de cette
        /// tranche ne compte pas), et d'où la ligne vers la menace est coupée à la hauteur de
        /// sonde (annexe B).</remarks>
        public int FindCoverPoints(in CoverQuery query, IList<Vector3> results)
        {
            Prepare();
            Vector3 around = query.Around;
            int count = 0;
            Window(around, query.Radius, out int i0, out int i1, out int j0, out int j1);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    int index = (j * _width) + i;
                    Vector3 center = CellCenter(index);
                    float distance = HorizontalDistance(center, around);
                    if (_cells[index] == Free && distance <= query.Radius && HasObstacleNextTo(center)
                        && !IsLineClear(new Vector3(center.X, query.ProbeHeight, center.Z), query.Threat))
                    {
                        _keys[count++] = Key(false, distance, index);
                    }
                }
            }

            return Emit(count, query.MaxResults, results);
        }

        private void Prepare()
        {
            // Met aussi à jour les cases reliées au joueur, dont dépendent les points d'apparition.
            _ = PlayableArea;
            if (_keys.Length != _cells.Length)
            {
                _keys = new ulong[_cells.Length];
            }
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X;
            float dz = a.Z - b.Z;
            return MathF.Sqrt((dx * dx) + (dz * dz));
        }

        /// <summary>Clé de tri : groupe, puis distance, puis numéro de case. Les bits d'un
        /// réel positif se rangent dans le même ordre que sa valeur.</summary>
        private static ulong Key(bool secondGroup, float distance, int index)
        {
            ulong group = secondGroup ? 1UL << 63 : 0UL;
            return group | ((ulong)(uint)BitConverter.SingleToInt32Bits(distance) << 32) | (uint)index;
        }

        private int Emit(int count, int maxResults, IList<Vector3> results)
        {
            Array.Sort(_keys, 0, count);
            int added = Math.Max(0, Math.Min(count, maxResults));
            for (int n = 0; n < added; n++)
            {
                results.Add(CellCenter((int)(_keys[n] & 0xFFFFFFFFUL)));
            }

            return added;
        }

        private void Window(Vector3 around, float radius, out int i0, out int i1, out int j0, out int j1)
        {
            // Borné au sol avant la conversion en entier : un rayon infini ou énorme ne déborde pas.
            float x0 = MathF.Max(_minX, around.X - radius);
            float x1 = MathF.Min(_maxX, around.X + radius);
            float z0 = MathF.Max(_minZ, around.Z - radius);
            float z1 = MathF.Min(_maxZ, around.Z + radius);
            if (!(x0 <= x1) || !(z0 <= z1))
            {
                i0 = j0 = 0;
                i1 = j1 = -1;
                return;
            }

            i0 = Math.Max(0, (int)MathF.Floor(x0 / NavCellSize) - _minI);
            i1 = Math.Min(_width - 1, (int)MathF.Floor(x1 / NavCellSize) - _minI);
            j0 = Math.Max(0, (int)MathF.Floor(z0 / NavCellSize) - _minJ);
            j1 = Math.Min(_depth - 1, (int)MathF.Floor(z1 / NavCellSize) - _minJ);
        }

        private bool HasClearance(Vector3 point, float clearance)
        {
            for (int n = 0; n < _boxes.Count; n++)
            {
                Box box = _boxes[n];
                float dx = MathF.Max(0f, MathF.Max(box.Min.X - point.X, point.X - box.Max.X));
                float dz = MathF.Max(0f, MathF.Max(box.Min.Z - point.Z, point.Z - box.Max.Z));
                if (BlocksNavigation(box) && (dx * dx) + (dz * dz) < clearance * clearance)
                {
                    return false;
                }
            }

            return true;
        }

        private bool HasObstacleNextTo(Vector3 center)
        {
            // Une boîte qui mord sur le carré des huit cases voisines.
            float reach = (1.5f * NavCellSize) - Epsilon;
            for (int n = 0; n < _boxes.Count; n++)
            {
                Box box = _boxes[n];
                if (BlocksNavigation(box)
                    && box.Min.X - center.X < reach && center.X - box.Max.X < reach
                    && box.Min.Z - center.Z < reach && center.Z - box.Max.Z < reach)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
