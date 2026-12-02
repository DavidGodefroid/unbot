using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Presentation
{
    /// <summary>Rôle d'un volume dans un modèle de robot (nommage et effets ; l'analyse de silhouette ne le lit pas).</summary>
    public enum PartRole
    {
        Chassis = 0,
        Leg = 1,
        Track = 2,
        Mast = 3,
        Housing = 4,
        Eye = 5,
        WeakPoint = 6,
        Weapon = 7,
        Rotor = 8,
        Exhaust = 9,
    }

    /// <summary>Ce que l'animation fait d'un segment rigide.</summary>
    public enum SegmentKind
    {
        /// <summary>Corps porteur : tous les autres segments le suivent.</summary>
        Root = 0,
        Leg = 1,
        Rotor = 2,

        /// <summary>Arme : recul au tir.</summary>
        Gun = 3,

        /// <summary>Partie haute de la Brute : balancement à la marche.</summary>
        Turret = 4,

        /// <summary>Bas d'une patte, du genou au pied : porté par sa <see cref="Leg"/>, il plie au genou.</summary>
        Shin = 5,
    }

    /// <summary>Un volume du modèle, dans le repère de la base du corps (au repos).</summary>
    public readonly struct ModelPart
    {
        public ModelPart(PartRole role, int segment, Surface surface, Vector3 min, Vector3 max, int firstVertex, int vertexCount)
        {
            Role = role;
            Segment = segment;
            Surface = surface;
            Min = min;
            Max = max;
            FirstVertex = firstVertex;
            VertexCount = vertexCount;
        }

        public PartRole Role { get; }
        public int Segment { get; }
        public Surface Surface { get; }

        /// <summary>Boîte englobante, repère de la base du corps.</summary>
        public Vector3 Min { get; }
        public Vector3 Max { get; }
        public Vector3 Center => (Min + Max) / 2f;
        public Vector3 Size => Max - Min;

        /// <summary>Premier sommet dans le maillage de son segment.</summary>
        public int FirstVertex { get; }
        public int VertexCount { get; }
        public int TriangleCount => VertexCount / 3;
    }

    /// <summary>Segment rigide : un maillage, un pivot. Les sommets sont relatifs au pivot.</summary>
    public sealed class ModelSegment
    {
        internal ModelSegment(SegmentKind kind, int parent, Vector3 pivot, int index)
        {
            Kind = kind;
            Parent = parent;
            Pivot = pivot;
            Index = index;
        }

        public SegmentKind Kind { get; }

        /// <summary>Segment porteur (toujours avant celui-ci dans la liste), −1 pour la racine.</summary>
        public int Parent { get; }

        /// <summary>Pivot au repos, repère de la base du corps.</summary>
        public Vector3 Pivot { get; }

        /// <summary>Rang parmi les segments de même sorte (patte, rotor).</summary>
        public int Index { get; }
        public MeshBuilder Mesh { get; } = new MeshBuilder();
    }

    /// <summary>
    /// Modèle d'un type de robot, généré par <see cref="RobotModels"/> à partir de ses réglages.
    /// Repère : base du corps (<see cref="Game.Core.Robots.RobotBody"/>), y vers le haut, z devant.
    /// </summary>
    public sealed class RobotModel
    {
        private readonly List<ModelSegment> _segments = new List<ModelSegment>();
        private readonly List<ModelPart> _parts = new List<ModelPart>();
        private ModelSegment _current;

        public RobotModel(RobotConfig config)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
        }

        public RobotConfig Config { get; }
        public RobotType Type => Config.Type;
        public IReadOnlyList<ModelSegment> Segments => _segments;
        public IReadOnlyList<ModelPart> Parts => _parts;

        /// <summary>Centre de la sphère du point faible : sur l'axe, à <c>weak_point.height_m</c>.</summary>
        public Vector3 WeakPoint => new Vector3(0f, Config.WeakPointHeightMeters, 0f);

        /// <summary>Bout du canon, à <c>muzzle_height_m</c> : départ de l'éclair de bouche.</summary>
        public Vector3 MuzzleTip { get; internal set; }

        /// <summary>Hauteur des hanches (ou du corps porteur) : référence de l'accroupissement.</summary>
        public float HipHeight { get; internal set; }

        public int TriangleCount
        {
            get
            {
                int count = 0;
                foreach (ModelSegment segment in _segments)
                {
                    count += segment.Mesh.TriangleCount;
                }

                return count;
            }
        }

        /// <summary>Ouvre un segment : les volumes ajoutés ensuite lui appartiennent. Rend son rang.</summary>
        public int Segment(SegmentKind kind, int parent, Vector3 pivot, int index = 0)
        {
            _current = new ModelSegment(kind, parent, pivot, index);
            _segments.Add(_current);
            return _segments.Count - 1;
        }

        /// <summary>Pavé centré en <paramref name="center"/>, repère de la base du corps.</summary>
        public void Box(PartRole role, Vector3 center, Vector3 size, Surface surface, Quaternion? rotation = null)
        {
            int first = _current.Mesh.VertexCount;
            _current.Mesh.AddBox(center - _current.Pivot, size, rotation ?? Quaternion.Identity, surface);
            Record(role, surface, first);
        }

        /// <summary>Barre de section carrée entre deux points.</summary>
        public void Strut(PartRole role, Vector3 from, Vector3 to, float thickness, Surface surface)
        {
            Vector3 axis = to - from;
            Box(role, (from + to) / 2f, new Vector3(thickness, thickness, axis.Length()), surface, FromTo(Vector3.UnitZ, axis));
        }

        public void Prism(PartRole role, Vector3 center, float bottom, float top, float length, int sides, Surface surface, Quaternion? rotation = null)
        {
            int first = _current.Mesh.VertexCount;
            _current.Mesh.AddPrism(center - _current.Pivot, bottom, top, length, sides, rotation ?? Quaternion.Identity, surface);
            Record(role, surface, first);
        }

        public void Gem(PartRole role, Vector3 center, float radius, Surface surface)
        {
            int first = _current.Mesh.VertexCount;
            _current.Mesh.AddGem(center - _current.Pivot, radius, surface);
            Record(role, surface, first);
        }

        /// <summary>Rotation qui amène <paramref name="from"/> sur la direction de <paramref name="to"/>.</summary>
        public static Quaternion FromTo(Vector3 from, Vector3 to)
        {
            Vector3 a = Vector3.Normalize(from);
            Vector3 b = Vector3.Normalize(to);
            Vector3 axis = Vector3.Cross(a, b);
            float dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
            if (axis.LengthSquared() < 1e-12f)
            {
                // Opposés : demi-tour autour d'un axe PERPENDICULAIRE à a.
                return dot > 0f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, MathF.Abs(a.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY)), MathF.PI);
            }

            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(dot));
        }

        private void Record(PartRole role, Surface surface, int first)
        {
            var (min, max) = _current.Mesh.Bounds(first);
            _parts.Add(new ModelPart(role, _segments.Count - 1, surface, min + _current.Pivot, max + _current.Pivot, first, _current.Mesh.VertexCount - first));
        }
    }
}
