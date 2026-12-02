using System.Collections.Generic;
using Game.AR.Tiers;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.AR
{
    /// <summary>
    /// Occlusion du rendu au niveau C (annexe E) : dessine dans la profondeur seule le maillage de
    /// <see cref="PlaneOcclusionMesh"/> (murs et meubles faits des plans détectés) avec le shader
    /// <c>Unbot/PlaneOcclusion</c> de <c>Resources/</c>, avant les robots. Inactif aux niveaux A
    /// et B, où la profondeur mesurée par <c>AROcclusionManager</c> fait ce travail. Le maillage
    /// est reconstruit sur le thread principal quand la liste des plans change ; il est dans le
    /// repère de la session, confondu avec celui du monde Unity (<see cref="ArRig"/> laisse
    /// l'origine XR à l'identité). Ni ombre ni sonde de lumière.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ, non observé sur appareil.</para>
    /// </summary>
    public sealed class PlaneOccluder : MonoBehaviour
    {
        /// <summary>Nom du shader dans <c>Resources/</c>.</summary>
        public const string ShaderResource = "PlaneOcclusion";

        static bool _reported;

        readonly List<Vector3> _vertices = new List<Vector3>();
        PlaneOcclusionMesh _model;
        Mesh _mesh;
        MeshRenderer _renderer;

        /// <summary>Crée l'objet de l'occlusion, inactif jusqu'au niveau C.</summary>
        public static PlaneOccluder Create(PlaneVoxelizer rules)
        {
            var go = new GameObject("Plane Occlusion");
            var occluder = go.AddComponent<PlaneOccluder>();
            occluder._model = new PlaneOcclusionMesh(rules);
            occluder._mesh = new Mesh { name = "Plane Occlusion" };
            occluder._mesh.MarkDynamic();
            go.AddComponent<MeshFilter>().sharedMesh = occluder._mesh;
            occluder._renderer = go.AddComponent<MeshRenderer>();
            occluder._renderer.shadowCastingMode = ShadowCastingMode.Off;
            occluder._renderer.receiveShadows = false;
            occluder._renderer.lightProbeUsage = LightProbeUsage.Off;
            occluder._renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            Shader shader = Resources.Load<Shader>(ShaderResource);
            if (shader == null && !_reported)
            {
                _reported = true;
                Debug.LogError($"Shader d'occlusion absent : Resources/{ShaderResource}.shader (Game.AR).");
            }

            occluder._renderer.sharedMaterial = shader != null ? new Material(shader) { name = "Plane Occlusion" } : null;
            occluder._renderer.enabled = false;
            return occluder;
        }

        /// <summary>Vrai tant que le maillage est dessiné (niveau C).</summary>
        public bool Active => _model != null && _model.Active;

        /// <summary>Une image, après la mise à jour des plans.</summary>
        /// <param name="active">Niveau C.</param>
        /// <param name="planes">Plans détectés.</param>
        /// <param name="camera">Position de la caméra, repère de la session (sol retenu).</param>
        public void Apply(bool active, PlaneSource planes, System.Numerics.Vector3 camera)
        {
            ArMarkers.Occluder.Begin();
            try
            {
                ApplyCore(active, planes, camera);
            }
            finally
            {
                ArMarkers.Occluder.End();
            }
        }

        void ApplyCore(bool active, PlaneSource planes, System.Numerics.Vector3 camera)
        {
            if (_model == null || planes == null
                || !_model.Update(active, planes.Version, planes.VerticalPlanes, planes.Planes, camera))
            {
                return;
            }

            _vertices.Clear();
            foreach (System.Numerics.Vector3 v in _model.Vertices)
            {
                _vertices.Add(new Vector3(v.X, v.Y, v.Z));
            }

            _mesh.Clear();
            _mesh.indexFormat = _vertices.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
            _mesh.SetVertices(_vertices);
            _mesh.SetTriangles(_model.Triangles, 0, true);
            _renderer.enabled = _model.Active && _vertices.Count > 0;
        }

        void OnDestroy()
        {
            if (_mesh != null)
            {
                Destroy(_mesh);
            }

            if (_renderer != null && _renderer.sharedMaterial != null)
            {
                Destroy(_renderer.sharedMaterial);
            }
        }
    }
}
