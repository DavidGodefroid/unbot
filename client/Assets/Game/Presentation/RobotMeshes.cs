using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using UnityEngine;

namespace Game.Presentation
{
    /// <summary>
    /// Maillages Unity des modèles purs de <see cref="RobotModels"/> : un par segment, quatre
    /// sous-maillages (métal, blindage, yeux, point faible), construits une fois par type de robot et partagés
    /// par tous les robots de ce type. Aucun asset : tout vient de <see cref="MeshBuilder"/>.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// </summary>
    public static class RobotMeshes
    {
        private static readonly Dictionary<RobotType, (RobotModel Model, Mesh[] Segments)> Cache = new Dictionary<RobotType, (RobotModel, Mesh[])>();
        private static readonly List<Mesh> Stale = new List<Mesh>();
        private static Mesh _gem;
        private static Mesh _box;

        /// <summary>Modèle et maillages de segments d'un type ; reconstruits si les réglages ont changé.</summary>
        public static (RobotModel Model, Mesh[] Segments) Of(RobotConfig config)
        {
            if (!Cache.TryGetValue(config.Type, out var entry) || entry.Model.Config != config)
            {
                if (entry.Segments != null)
                {
                    // Réglages changés : les anciens maillages servent peut-être encore à des robots affichés.
                    Stale.AddRange(entry.Segments);
                }

                RobotModel model = RobotModels.Build(config);
                var meshes = new Mesh[model.Segments.Count];
                for (int i = 0; i < meshes.Length; i++)
                {
                    meshes[i] = ToMesh(model.Segments[i].Mesh, false);
                }

                entry = (model, meshes);
                Cache[config.Type] = entry;
            }

            return entry;
        }

        /// <summary>Détruit les maillages remplacés par un changement de réglages. À n'appeler que sans
        /// robot affiché (<see cref="WorldViews"/> le fait quand la scène n'en a plus).</summary>
        public static void ReleaseStale()
        {
            foreach (Mesh mesh in Stale)
            {
                Object.Destroy(mesh);
            }

            Stale.Clear();
        }

        /// <summary>Gemme de rayon 1 (éclair, souffle, impact), un seul sous-maillage.</summary>
        public static Mesh Gem => _gem != null ? _gem : _gem = Unit(true);

        /// <summary>Pavé de côté 1 (éclats), un seul sous-maillage.</summary>
        public static Mesh Box => _box != null ? _box : _box = Unit(false);

        private static Mesh Unit(bool gem)
        {
            var builder = new MeshBuilder();
            if (gem)
            {
                builder.AddGem(System.Numerics.Vector3.Zero, 1f, Surface.Glow);
            }
            else
            {
                builder.AddBox(System.Numerics.Vector3.Zero, System.Numerics.Vector3.One, System.Numerics.Quaternion.Identity, Surface.Metal);
            }

            return ToMesh(builder, true);
        }

        /// <summary>Copie un maillage pur dans un <see cref="Mesh"/> : un sous-maillage par
        /// <see cref="Surface"/>, ou un seul si <paramref name="merge"/>.</summary>
        public static Mesh ToMesh(MeshBuilder builder, bool merge)
        {
            var vertices = new List<Vector3>(builder.VertexCount);
            var normals = new List<Vector3>(builder.VertexCount);
            for (int i = 0; i < builder.VertexCount; i++)
            {
                vertices.Add(SceneShapes.ToUnity(builder.Positions[i]));
                normals.Add(SceneShapes.ToUnity(builder.Normals[i]));
            }

            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.subMeshCount = merge ? 1 : MeshBuilder.SurfaceCount;
            var all = new List<int>();
            for (int s = 0; s < MeshBuilder.SurfaceCount; s++)
            {
                var triangles = new List<int>(builder.Triangles((Surface)s));
                if (merge)
                {
                    all.AddRange(triangles);
                }
                else
                {
                    mesh.SetTriangles(triangles, s);
                }
            }

            if (merge)
            {
                mesh.SetTriangles(all, 0);
            }

            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
