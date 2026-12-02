using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Testing
{
    /// <summary>
    /// Monde synthétique pour les tests : un sol rectangulaire à y = 0 et des boîtes alignées
    /// sur les axes, qu'on peut ajouter et retirer en cours de test. Suit les conventions de
    /// <see cref="IWorldGeometry"/> et de l'annexe E. Le sol arrête les rayons qui descendent ;
    /// seules les boîtes comptent comme obstacles pour le reste. Les faces d'une boîte en font
    /// partie : un rayon ou un segment qui la frôle est arrêté, un point posé sur une face est
    /// occupé. Les points d'apparition sont toujours pris parmi les cases reliées à la case du
    /// joueur (un robot placé dans une zone fermée n'aurait ni chemin ni ligne de tir) ; le
    /// dégagement d'apparition et le voisinage d'un obstacle ne regardent que les boîtes qui
    /// mordent sur la tranche de navigation. Après construction, les requêtes n'allouent rien.
    /// </summary>
    public sealed partial class FakeWorldGeometry
    {
        private readonly List<Box> _boxes = new List<Box>();
        private readonly float _minX;
        private readonly float _minZ;
        private readonly float _maxX;
        private readonly float _maxZ;
        private int _nextId = 1;

        /// <summary>Crée un sol vide couvrant [minX, maxX] × [minZ, maxZ].</summary>
        /// <param name="navCellSize">Côté d'une case de navigation, en mètres.</param>
        /// <param name="navSliceMin">Bas de la tranche qui doit être vide au-dessus d'une case libre.</param>
        /// <param name="navSliceMax">Haut de cette tranche.</param>
        /// <param name="lineEndMargin">Longueur ignorée à chaque bout par <see cref="IsLineClear"/>.</param>
        /// <param name="pose">Pose du joueur à suivre (voir <see cref="Follow"/>), ou <c>null</c> pour une
        /// position posée à la main par <see cref="PlayerPosition"/>.</param>
        public FakeWorldGeometry(
            float minX,
            float minZ,
            float maxX,
            float maxZ,
            float navCellSize = 0.2f,
            float navSliceMin = 0.2f,
            float navSliceMax = 1.8f,
            float lineEndMargin = 0.2f,
            IPlayerPose? pose = null)
        {
            if (!(maxX > minX) || !(maxZ > minZ) || !(navCellSize > 0f))
            {
                throw new ArgumentException("Le sol et la case doivent avoir une taille positive.");
            }

            _minX = minX;
            _minZ = minZ;
            _maxX = maxX;
            _maxZ = maxZ;
            NavCellSize = navCellSize;
            NavSliceMin = navSliceMin;
            NavSliceMax = navSliceMax;
            LineEndMargin = lineEndMargin;
            DetectedFloorArea = (maxX - minX) * (maxZ - minZ);
            _pose = pose;
            InitNavigation();
        }

        /// <inheritdoc />
        public float NavCellSize { get; }

        public float NavSliceMin { get; }

        public float NavSliceMax { get; }

        public float LineEndMargin { get; }

        /// <inheritdoc />
        /// <remarks>Vaut l'aire du rectangle de sol ; modifiable pour simuler un scan en cours.</remarks>
        public float DetectedFloorArea { get; set; }

        /// <summary>Ajoute une boîte pleine et renvoie son identifiant.</summary>
        public int AddBox(Vector3 min, Vector3 max)
        {
            if (!(max.X > min.X) || !(max.Y > min.Y) || !(max.Z > min.Z))
            {
                throw new ArgumentException("La boîte doit avoir un volume positif.");
            }

            int id = _nextId++;
            _boxes.Add(new Box(id, min, max));
            OnBoxesChanged();
            return id;
        }

        /// <summary>Retire une boîte. Renvoie faux si l'identifiant est inconnu.</summary>
        public bool RemoveBox(int id)
        {
            for (int n = 0; n < _boxes.Count; n++)
            {
                if (_boxes[n].Id == id)
                {
                    _boxes.RemoveAt(n);
                    OnBoxesChanged();
                    return true;
                }
            }

            return false;
        }

        /// <inheritdoc />
        /// <remarks>Un rayon qui part de l'intérieur d'une boîte touche à distance nulle.</remarks>
        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit)
        {
            if (Cast(origin, direction, 0f, maxDistance, out float distance))
            {
                hit = new GeometryHit(origin + (direction * distance), distance);
                return true;
            }

            hit = default;
            return false;
        }

        /// <inheritdoc />
        /// <remarks>Un segment plus court que deux marges est toujours dégagé.</remarks>
        public bool IsLineClear(Vector3 a, Vector3 b)
        {
            Vector3 delta = b - a;
            float length = delta.Length();
            if (length <= 2f * LineEndMargin)
            {
                return true;
            }

            return !Cast(a, delta / length, LineEndMargin, length - LineEndMargin, out _);
        }

        /// <inheritdoc />
        public bool IsOccupied(Vector3 position)
        {
            for (int n = 0; n < _boxes.Count; n++)
            {
                Box box = _boxes[n];
                if (position.X >= box.Min.X && position.X <= box.Max.X
                    && position.Y >= box.Min.Y && position.Y <= box.Max.Y
                    && position.Z >= box.Min.Z && position.Z <= box.Max.Z)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool Slab(float origin, float direction, float min, float max, ref float near, ref float far)
        {
            if (MathF.Abs(direction) < 1e-9f)
            {
                return origin >= min && origin <= max;
            }

            float a = (min - origin) / direction;
            float b = (max - origin) / direction;
            near = MathF.Max(near, MathF.Min(a, b));
            far = MathF.Min(far, MathF.Max(a, b));
            return near <= far;
        }

        /// <summary>Premier obstacle le long du rayon entre les distances <paramref name="from"/>
        /// et <paramref name="to"/>.</summary>
        private bool Cast(Vector3 origin, Vector3 direction, float from, float to, out float distance)
        {
            float best = float.PositiveInfinity;
            for (int n = 0; n < _boxes.Count; n++)
            {
                Box box = _boxes[n];
                float near = from;
                float far = to;
                if (Slab(origin.X, direction.X, box.Min.X, box.Max.X, ref near, ref far)
                    && Slab(origin.Y, direction.Y, box.Min.Y, box.Max.Y, ref near, ref far)
                    && Slab(origin.Z, direction.Z, box.Min.Z, box.Max.Z, ref near, ref far)
                    && near < best)
                {
                    best = near;
                }
            }

            if (direction.Y < 0f && origin.Y > 0f)
            {
                float floor = -origin.Y / direction.Y;
                float x = origin.X + (direction.X * floor);
                float z = origin.Z + (direction.Z * floor);
                if (floor >= from && floor <= to && floor < best && x >= _minX && x <= _maxX && z >= _minZ && z <= _maxZ)
                {
                    best = floor;
                }
            }

            distance = best;
            return !float.IsPositiveInfinity(best);
        }

        partial void InitNavigation();

        partial void OnBoxesChanged();

        private readonly struct Box
        {
            public Box(int id, Vector3 min, Vector3 max)
            {
                Id = id;
                Min = min;
                Max = max;
            }

            public int Id { get; }

            public Vector3 Min { get; }

            public Vector3 Max { get; }
        }
    }
}
