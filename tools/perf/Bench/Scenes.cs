using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.Tiers;
using Game.AR.World;
using Game.Core.Contracts;
using Game.Core.Testing;

namespace Game.Perf
{
    /// <summary>
    /// Scènes synthétiques du banc, repère du jeu confondu avec celui de la session (sol à y = 0),
    /// boîtes décalées de 3 et 7 cm hors des limites de voxel (le cas ordinaire d'un vrai lieu).
    /// Une scène donne les boîtes (<see cref="FakeWorldGeometry"/>, qui rend les images de
    /// profondeur), les plans que verrait la détection du niveau C, et deux trajets de caméra :
    /// le scan (couverture de la scène) et le jeu (le joueur tourne sur place et se déplace un peu).
    /// </summary>
    internal sealed class Scene
    {
        public const int Columns = 80;
        public const int Rows = 60;

        /// <summary>Focale en pixels : champ de 67° × 53°, comme les tests de conformité.</summary>
        public const float Focal = 60f;

        static readonly Vector3 Shift = new Vector3(0.03f, 0f, 0.07f);

        readonly List<(Vector3 Min, Vector3 Max)> _boxes = new List<(Vector3, Vector3)>();

        Scene(string name, float minX, float minZ, float maxX, float maxZ, Vector3 player)
        {
            Name = name;
            (MinX, MinZ, MaxX, MaxZ) = (minX + Shift.X, minZ + Shift.Z, maxX + Shift.X, maxZ + Shift.Z);
            Fake = new FakeWorldGeometry(MinX, MinZ, MaxX, MaxZ);
            Player = player + Shift;
            Fake.PlayerPosition = Player;
        }

        public string Name { get; }
        public FakeWorldGeometry Fake { get; }

        // Emprise du sol et joueur, repère de la session.
        public float MinX { get; }
        public float MinZ { get; }
        public float MaxX { get; }
        public float MaxZ { get; }
        public Vector3 Player { get; }

        // Plans que la détection du niveau C donnerait.
        public List<VerticalPlane> Vertical { get; } = new List<VerticalPlane>();
        public List<HorizontalPlane> Horizontal { get; } = new List<HorizontalPlane>();

        public HorizontalPlane FloorPlane => HorizontalPlane.FromBounds(0f, MinX, MinZ, MaxX, MaxZ);

        /// <summary>Pièce de 6 × 5 m : canapé, table basse, bibliothèque, fauteuil, buffet.</summary>
        public static Scene Room()
        {
            var scene = new Scene("pièce 6 × 5 m", -3f, -2.5f, 3f, 2.5f, new Vector3(0f, 1.6f, -1.8f));
            scene.Walls(2.5f);
            scene.Box(-1.2f, 0f, 1.6f, 1.2f, 0.8f, 2.5f);
            scene.Box(-0.6f, 0f, -0.4f, 0.6f, 0.45f, 0.4f);
            scene.Box(-3f, 0f, 0.5f, -2.6f, 2f, 1.7f);
            scene.Box(1.8f, 0f, -1.9f, 2.6f, 0.9f, -1.1f);
            scene.Box(2.5f, 0f, 0.2f, 3f, 0.9f, 1.8f);
            scene.FinishPlanes();
            return scene;
        }

        /// <summary>Salle de 15 × 15 m : la pièce de <c>PlaneVolumesTests.Room</c> (quatre murs,
        /// huit tables, un lit) avec six cloisons droites (obliques dans la version des plans,
        /// voir <see cref="ReferencePlanes"/>) et quatre poteaux.</summary>
        public static Scene Hall()
        {
            var scene = new Scene("salle 15 × 15 m", -7.5f, -7.5f, 7.5f, 7.5f, new Vector3(0f, 1.6f, -5f));
            scene.Walls(2.5f);
            for (int n = 0; n < 6; n++)
            {
                float x = -6f + (2.4f * n);
                scene.Box(x, 0f, -2f, x + 0.1f, 2f, 2f);
            }

            for (int n = 0; n < 8; n++)
            {
                float x = -6.5f + (1.6f * n);
                scene.Box(x, 0f, 4f, x + 1f, 0.75f, 6f);
            }

            scene.Box(-6f, 0f, -6.5f, -4f, 0.5f, -4f);
            foreach (float x in new[] { -4f, 4f })
            {
                foreach (float z in new[] { -4.5f, 3f })
                {
                    scene.Box(x - 0.2f, 0f, z - 0.2f, x + 0.2f, 2.5f, z + 0.2f);
                }
            }

            // Niveau C : la scène de référence du coût du niveau C (client/README.md), murs compris.
            scene.Vertical.Clear();
            ReferencePlanes(scene.Vertical, scene.Horizontal);
            return scene;
        }

        /// <summary>Extérieur de 30 × 30 m : rue de 6 m bordée de voitures garées, deux façades à
        /// 9 m du milieu, poteaux, abri de bus. Aucun mur autour : la profondeur ne voit souvent rien.</summary>
        public static Scene Outdoor()
        {
            var scene = new Scene("extérieur 30 × 30 m", -15f, -15f, 15f, 15f, new Vector3(0f, 1.6f, 0f));
            for (int n = 0; n < 5; n++)
            {
                float z = -12f + (5.5f * n);
                scene.Box(-4.8f, 0f, z, -3f, 1.5f, z + 4.4f);
                scene.Box(3f, 0f, z + 2f, 4.8f, 1.5f, z + 6.4f > 15f ? 15f : z + 6.4f);
            }

            scene.Box(-10f, 0f, -15f, -9f, 8f, 15f);
            scene.Box(9f, 0f, -15f, 10f, 8f, 15f);
            for (int n = 0; n < 6; n++)
            {
                float z = -12.5f + (5f * n);
                scene.Box(-6f, 0f, z, -5.85f, 3f, z + 0.15f);
            }

            scene.Box(5.5f, 0f, -2f, 7.5f, 2.4f, -1.8f);
            scene.Box(5.5f, 2.3f, -2f, 7.5f, 2.4f, -0.5f);
            scene.FinishPlanes();
            return scene;
        }

        /// <summary>Plans de <c>PlaneVolumesTests.Room</c> (tests du niveau C), recopiés tels quels :
        /// pièce de 15 × 15 m, quatre murs de 2,5 m, six cloisons obliques, sol, huit tables, un lit.</summary>
        public static void ReferencePlanes(List<VerticalPlane> vertical, List<HorizontalPlane> horizontal)
        {
            vertical.Add(VerticalPlane.Rectangle(new Vector3(-7.5f, 0f, -7.5f), new Vector3(7.5f, 0f, -7.5f), 0f, 2.5f, Vector3.UnitZ));
            vertical.Add(VerticalPlane.Rectangle(new Vector3(-7.5f, 0f, 7.5f), new Vector3(7.5f, 0f, 7.5f), 0f, 2.5f, -Vector3.UnitZ));
            vertical.Add(VerticalPlane.Rectangle(new Vector3(-7.5f, 0f, -7.5f), new Vector3(-7.5f, 0f, 7.5f), 0f, 2.5f, Vector3.UnitX));
            vertical.Add(VerticalPlane.Rectangle(new Vector3(7.5f, 0f, -7.5f), new Vector3(7.5f, 0f, 7.5f), 0f, 2.5f, -Vector3.UnitX));
            for (int n = 0; n < 6; n++)
            {
                float x = -6f + (2.4f * n);
                vertical.Add(VerticalPlane.Rectangle(new Vector3(x, 0f, -2f), new Vector3(x + 2f, 0f, 2f), 0f, 2f, Vector3.Normalize(new Vector3(-2f, 0f, 1f))));
            }

            horizontal.Add(Quad(0f, -7.5f, -7.5f, 7.5f, 7.5f));
            for (int n = 0; n < 8; n++)
            {
                float x = -6.5f + (1.6f * n);
                horizontal.Add(Quad(0.75f, x, 4f, x + 1f, 6f));
            }

            horizontal.Add(Quad(0.5f, -6f, -6.5f, -4f, -4f));
        }

        public static HorizontalPlane Quad(float height, float minX, float minZ, float maxX, float maxZ)
        {
            return HorizontalPlane.FromBoundary(height, new[] { new Vector2(minX, minZ), new Vector2(maxX, minZ), new Vector2(maxX, maxZ), new Vector2(minX, maxZ) });
        }

        void Walls(float height)
        {
            Fake.AddWalls(height);
            // Faces intérieures seulement : seules elles sont vues, donc détectées.
            Vertical.Add(VerticalPlane.Rectangle(new Vector3(MinX, 0f, MinZ), new Vector3(MaxX, 0f, MinZ), 0f, height, Vector3.UnitZ));
            Vertical.Add(VerticalPlane.Rectangle(new Vector3(MinX, 0f, MaxZ), new Vector3(MaxX, 0f, MaxZ), 0f, height, -Vector3.UnitZ));
            Vertical.Add(VerticalPlane.Rectangle(new Vector3(MinX, 0f, MinZ), new Vector3(MinX, 0f, MaxZ), 0f, height, Vector3.UnitX));
            Vertical.Add(VerticalPlane.Rectangle(new Vector3(MaxX, 0f, MinZ), new Vector3(MaxX, 0f, MaxZ), 0f, height, -Vector3.UnitX));
        }

        void Box(float x0, float y0, float z0, float x1, float y1, float z1)
        {
            var min = new Vector3(x0, y0, z0) + Shift;
            var max = new Vector3(x1, y1, z1) + Shift;
            Fake.AddBox(min, max);
            _boxes.Add((min, max));
        }

        /// <summary>Plans que la détection donnerait pour les boîtes : chaque face verticale d'au
        /// moins 50 cm de côté (hypothèse du banc de comparaison des niveaux), chaque dessus entre
        /// 30 cm du sol et 1,8 m, et le sol.</summary>
        void FinishPlanes()
        {
            Horizontal.Add(FloorPlane);
            foreach ((Vector3 min, Vector3 max) in _boxes)
            {
                float height = max.Y - min.Y;
                if (height >= 0.5f)
                {
                    if (max.X - min.X >= 0.5f)
                    {
                        Vertical.Add(VerticalPlane.Rectangle(new Vector3(min.X, 0f, min.Z), new Vector3(max.X, 0f, min.Z), min.Y, max.Y, -Vector3.UnitZ));
                        Vertical.Add(VerticalPlane.Rectangle(new Vector3(min.X, 0f, max.Z), new Vector3(max.X, 0f, max.Z), min.Y, max.Y, Vector3.UnitZ));
                    }

                    if (max.Z - min.Z >= 0.5f)
                    {
                        Vertical.Add(VerticalPlane.Rectangle(new Vector3(min.X, 0f, min.Z), new Vector3(min.X, 0f, max.Z), min.Y, max.Y, -Vector3.UnitX));
                        Vertical.Add(VerticalPlane.Rectangle(new Vector3(max.X, 0f, min.Z), new Vector3(max.X, 0f, max.Z), min.Y, max.Y, Vector3.UnitX));
                    }
                }

                // Un dessus plus haut que les yeux (toit d'un abri, d'un immeuble) n'est jamais vu.
                if (max.Y > 0.3f && max.Y < 1.8f && max.X - min.X >= 0.5f && max.Z - min.Z >= 0.5f)
                {
                    Horizontal.Add(Quad(max.Y, min.X, min.Z, max.X, max.Z));
                }
            }
        }

        /// <summary>Poses du scan : un tour (8 caps, 3 inclinaisons) tous les 3 m sur les cases
        /// libres, en finissant près du joueur.</summary>
        public List<Pose> ScanPath()
        {
            var stops = new List<Vector3>();
            for (float z = MinZ + 1f; z < MaxZ; z += 3f)
            {
                for (float x = MinX + 1f; x < MaxX; x += 3f)
                {
                    if (Fake.IsWalkable(new Vector3(x, 0f, z)))
                    {
                        stops.Add(new Vector3(x, 1.5f, z));
                    }
                }
            }

            stops.Sort((a, b) => Vector3.DistanceSquared(b, Player).CompareTo(Vector3.DistanceSquared(a, Player)));
            stops.Add(Player);
            var poses = new List<Pose>();
            foreach (Vector3 stop in stops)
            {
                foreach (float pitch in new[] { -0.15f, 0.35f, 0.9f })
                {
                    for (int n = 0; n < 8; n++)
                    {
                        poses.Add(Look(stop, n * MathF.PI / 4f, pitch));
                    }
                }
            }

            return poses;
        }

        /// <summary>Poses du jeu : le joueur tourne sur lui-même en 4 s, regarde un peu vers le bas
        /// puis vers le haut, et se déplace de 50 cm.</summary>
        public List<Pose> PlayPath(int frames)
        {
            var poses = new List<Pose>();
            for (int i = 0; i < frames; i++)
            {
                float t = i / 30f;
                var at = Player + new Vector3(0.5f * MathF.Sin(t * 0.7f), -0.1f * MathF.Sin(t * 1.3f), 0.25f * MathF.Sin(t * 0.5f));
                poses.Add(Look(at, t * MathF.PI / 2f, 0.25f + (0.3f * MathF.Sin(t * 1.1f))));
            }

            return poses;
        }

        static Pose Look(Vector3 at, float yaw, float pitch) => new Pose(at, Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0f));

        /// <summary>Image de profondeur rendue depuis une pose : distance le long de l'axe
        /// optique, 0 quand rien n'est touché à moins de <paramref name="range"/> mètres ; bruit
        /// gaussien d'écart type <paramref name="sigma"/> tiré d'un générateur local.</summary>
        public DepthFrame Render(in Pose pose, float range, float sigma, ref uint seed)
        {
            var depth = new float[Columns * Rows];
            for (int v = 0; v < Rows; v++)
            {
                for (int u = 0; u < Columns; u++)
                {
                    var ray = new Vector3((u + 0.5f - (Columns / 2f)) / Focal, -(v + 0.5f - (Rows / 2f)) / Focal, 1f);
                    float scale = ray.Length();
                    bool hit = Fake.Raycast(pose.Position, Vector3.Transform(ray / scale, pose.Rotation), range, out GeometryHit found);
                    if (!hit && pose.Position.Y > 0f)
                    {
                        // FakeWorldGeometry ne rend pas le sol au-delà de son rectangle : un sol infini dehors.
                        Vector3 direction = Vector3.Transform(ray / scale, pose.Rotation);
                        float toFloor = direction.Y < -1e-4f ? pose.Position.Y / -direction.Y : float.MaxValue;
                        hit = toFloor <= range;
                        found = new GeometryHit(pose.Position + (direction * toFloor), toFloor);
                    }

                    depth[(v * Columns) + u] = hit ? (found.Distance / scale) + (sigma * Gaussian(ref seed)) : 0f;
                }
            }

            return new DepthFrame(depth, null, Columns, Rows, Focal, Focal, Columns / 2f, Rows / 2f, pose);
        }

        static float Gaussian(ref uint seed)
        {
            float u1 = (Next(ref seed) + 1f) / 16777217f;
            float u2 = Next(ref seed) / 16777216f;
            return MathF.Sqrt(-2f * MathF.Log(u1)) * MathF.Cos(2f * MathF.PI * u2);
        }

        static uint Next(ref uint seed)
        {
            seed = unchecked((seed * 1664525u) + 1013904223u);
            return seed >> 8;
        }
    }
}
