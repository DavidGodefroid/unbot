using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.Core.Contracts;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Pixels mixtes : au bord d'un objet, un capteur de profondeur rend une valeur intermédiaire
    /// entre l'objet et le fond. Scène : une boîte à 2 m devant un mur à 4 m, caméra tenue à la
    /// main (± 1 cm, ± 0,5°). Chaque pixel voisin d'un saut de profondeur de plus de 30 cm
    /// reçoit, une image sur deux, une profondeur tirée au hasard entre les deux côtés du saut.
    /// Un « fantôme » est un voxel plein à plus d'un voxel de toute surface de la référence.
    /// </summary>
    public sealed class OccupancyMixedPixelTests
    {
        const int Columns = 80;
        const int Rows = 60;
        const float Focal = 66.25f;
        const float Voxel = 0.1f;
        const float Noise = 0.005f;

        readonly float[] _clean = new float[Columns * Rows];
        readonly float[] _depth = new float[Columns * Rows];
        uint _seed;

        float NextUnit()
        {
            _seed = unchecked((_seed * 1664525u) + 1013904223u);
            return (_seed >> 8) / 16777216f;
        }

        static FakeWorldGeometry Scene()
        {
            var world = new FakeWorldGeometry(-4f, -1f, 4f, 6f);
            world.AddBox(new Vector3(-4f, 0f, 4f), new Vector3(4f, 3f, 4.2f));
            world.AddBox(new Vector3(-0.43f, 0f, 2.03f), new Vector3(0.37f, 1.75f, 2.43f));

            // Poteau de 6 cm à 3 m : à peine plus d'un échantillon de large.
            world.AddBox(new Vector3(1f, 0f, 3f), new Vector3(1.06f, 2f, 3.06f));
            return world;
        }

        DepthFrame Render(FakeWorldGeometry world, Pose pose)
        {
            for (int v = 0; v < Rows; v++)
            {
                for (int u = 0; u < Columns; u++)
                {
                    var ray = new Vector3((u + 0.5f - (Columns / 2f)) / Focal, -(v + 0.5f - (Rows / 2f)) / Focal, 1f);
                    float scale = ray.Length();
                    bool hit = world.Raycast(pose.Position, Vector3.Transform(ray / scale, pose.Rotation), 50f, out GeometryHit found);
                    _clean[(v * Columns) + u] = hit ? found.Distance / scale : 0f;
                }
            }

            for (int v = 0; v < Rows; v++)
            {
                for (int u = 0; u < Columns; u++)
                {
                    int index = (v * Columns) + u;
                    float d = _clean[index];
                    float other = d;
                    Farthest(d, u > 0 ? _clean[index - 1] : 0f, ref other);
                    Farthest(d, u < Columns - 1 ? _clean[index + 1] : 0f, ref other);
                    Farthest(d, v > 0 ? _clean[index - Columns] : 0f, ref other);
                    Farthest(d, v < Rows - 1 ? _clean[index + Columns] : 0f, ref other);
                    bool mixed = d > 0f && MathF.Abs(other - d) > 0.3f && NextUnit() < 0.5f;
                    float noise = Noise * ((2f * NextUnit()) - 1f);
                    _depth[index] = d == 0f ? 0f : (mixed ? d + ((other - d) * NextUnit()) : d) + noise;
                }
            }

            return new DepthFrame(_depth, null, Columns, Rows, Focal, Focal, Columns / 2f, Rows / 2f, pose);
        }

        static void Farthest(float d, float neighbour, ref float other)
        {
            if (neighbour > 0f && MathF.Abs(neighbour - d) > MathF.Abs(other - d))
            {
                other = neighbour;
            }
        }

        static bool IsNearASurface(FakeWorldGeometry world, Vector3 center)
        {
            if (center.Y <= Voxel + 0.06f)
            {
                return true;
            }

            for (int k = 0; k < 27; k++)
            {
                var step = new Vector3((k % 3) - 1, ((k / 3) % 3) - 1, (k / 9) - 1);
                if (world.IsOccupied(center + (step * (Voxel + 0.001f))))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Part pleine d'une colonne de voxels entre 1 m et 1,6 m de haut.</summary>
        static float ColumnShare(OccupancySnapshot snapshot, float x, float z)
        {
            int cells = 0;
            int filled = 0;
            for (float y = 1.05f; y < 1.6f; y += Voxel)
            {
                cells++;
                filled += snapshot.IsOccupied(new Vector3(x, y, z)) ? 1 : 0;
            }

            return (float)filled / cells;
        }

        /// <summary>Intègre des images jusqu'au dernier palier et compte les fantômes à chaque
        /// palier. Rend aussi la part pleine du milieu de la face avant de la boîte, de ses deux
        /// colonnes de bord (où elle ne mord que de 7 cm sur ses voxels) et du poteau.</summary>
        void Run(IntegrationRule rule, int[] checkpoints, int[] ghosts, out float front, out float edges, out float pole)
        {
            _seed = 20261202u;
            FakeWorldGeometry world = Scene();
            var grid = new OccupancyGrid(new OccupancySettings { Rule = rule });
            var full = new List<VoxelIndex>();
            int next = 0;
            for (int image = 1; next < checkpoints.Length; image++)
            {
                var position = new Vector3(0.02f * (NextUnit() - 0.5f), 1.5f + (0.02f * (NextUnit() - 0.5f)), 0.02f * (NextUnit() - 0.5f));
                Quaternion rotation = Quaternion.CreateFromYawPitchRoll(0.0175f * (NextUnit() - 0.5f), 0.0175f * (NextUnit() - 0.5f), 0f);
                grid.Integrate(Render(world, new Pose(position, rotation)));
                if (image < checkpoints[next])
                {
                    continue;
                }

                grid.Publish();
                full.Clear();
                grid.Snapshot.CopyFullVoxels(-5f, 5f, full);
                int count = 0;
                foreach (VoxelIndex voxel in full)
                {
                    count += IsNearASurface(world, new Vector3(voxel.X + 0.5f, voxel.Y + 0.5f, voxel.Z + 0.5f) * Voxel) ? 0 : 1;
                }

                ghosts[next++] = count;
            }

            OccupancySnapshot snapshot = grid.Snapshot;
            front = 0f;
            for (float x = -0.35f; x < 0.3f; x += Voxel)
            {
                front += ColumnShare(snapshot, x, 2.05f) / 7f;
            }

            edges = (ColumnShare(snapshot, -0.45f, 2.05f) + ColumnShare(snapshot, 0.35f, 2.05f)) / 2f;
            pole = ColumnShare(snapshot, 1.03f, 3.03f);
        }

        // Mesuré, fantômes après 30 / 60 / 120 images, puis part pleine du milieu de la face de
        // la boîte, de ses bords et du poteau :
        //   Literal       14 / 22 / 40    100 %   50 %    0 %
        //   HitProtects   19 / 29 / 50    100 %   83 %  100 %
        //   SurfaceAware  14 / 14 / 30    100 %   83 %   83 %
        // Avant le traitement des discontinuités, SurfaceAware donnait 96 / 180 / 275 : la
        // normale estimée à travers le saut de profondeur allongeait la marge d'arrêt jusqu'à
        // ne plus rien vider derrière le bord. Après, 18 / 20 / 37 tant que la marge comptée
        // depuis le plan de la surface était de 15 cm au lieu d'un voxel. La lecture littérale a moins de fantômes parce
        // qu'elle vide tout ce qui est mince : le poteau n'existe pas pour elle, et les bords de
        // la boîte à moitié.
        [Test]
        public void GhostVoxelsBehindObjectEdgesStayAtTheLevelOfTheLiteralRule()
        {
            int[] checkpoints = { 30, 60, 120 };
            var ghosts = new Dictionary<IntegrationRule, int[]>();
            var edges = new Dictionary<IntegrationRule, float>();
            var poles = new Dictionary<IntegrationRule, float>();
            foreach (IntegrationRule rule in new[] { IntegrationRule.Literal, IntegrationRule.HitProtects, IntegrationRule.SurfaceAware })
            {
                ghosts[rule] = new int[checkpoints.Length];
                Run(rule, checkpoints, ghosts[rule], out float front, out float edge, out float pole);
                edges[rule] = edge;
                poles[rule] = pole;
                Console.WriteLine($"pixels mixtes, {rule} : fantômes après 30 / 60 / 120 images = {ghosts[rule][0]} / {ghosts[rule][1]} / {ghosts[rule][2]}, boîte pleine à {front:P0} (milieu) et {edge:P0} (bords), poteau à {pole:P0}");
                Assert.AreEqual(1f, front, 1e-3f, "la face de la boîte reste pleine");
            }

            for (int n = 0; n < checkpoints.Length; n++)
            {
                Assert.LessOrEqual(
                    ghosts[IntegrationRule.SurfaceAware][n],
                    1.5 * ghosts[IntegrationRule.Literal][n],
                    $"fantômes après {checkpoints[n]} images : au plus 1,5 fois la lecture littérale");
            }

            // Sans vider ce qui est mince, contrairement à la lecture littérale.
            Assert.GreaterOrEqual(edges[IntegrationRule.SurfaceAware], 0.8f, "bords de la boîte");
            Assert.GreaterOrEqual(poles[IntegrationRule.SurfaceAware], 0.8f, "poteau");
            Assert.LessOrEqual(poles[IntegrationRule.Literal], 0.2f, "la lecture littérale ne voit pas le poteau");
        }
    }
}
