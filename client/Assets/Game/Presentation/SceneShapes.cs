using System.Collections.Generic;
using UnityEngine;

namespace Game.Presentation
{
    /// <summary>
    /// Formes simples et leurs matériaux. Les matériaux viennent de <see cref="PresentationAssets"/>
    /// (assets texte qui référencent URP Lit et Unlit, embarqués par <c>Resources/</c>), teintés par
    /// copie mise en cache : une copie par couleur pour toute la partie. Aucun
    /// <c>Shader.Find</c>, aucun matériau par défaut. Les formes n'ont pas de collisionneur : la
    /// touche est calculée par <c>Game.Core</c>. ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// </summary>
    /// <remarks>
    /// Occlusion par le décor réel (AR Foundation 6.3.5, documentation « Configure occlusion » :
    /// sur téléphone, c'est <c>ARCameraBackground</c> qui l'applique avec <c>AROcclusionManager</c>) :
    /// les robots doivent être OPAQUES et ÉCRIRE LA PROFONDEUR. Les trois matériaux le sont
    /// (<c>_Surface</c> 0, <c>_ZWrite</c> 1, file 2000) ; une copie garde ces réglages.
    /// </remarks>
    public static class SceneShapes
    {
        public static readonly Color DarkMetal = new Color(0.16f, 0.17f, 0.19f);
        public static readonly Color Accent = new Color(1f, 0.55f, 0.1f);

        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");
        private static readonly Dictionary<PrimitiveType, Mesh> Meshes = new Dictionary<PrimitiveType, Mesh>();
        private static readonly Dictionary<(int, Color), Material> Tinted = new Dictionary<(int, Color), Material>();
        private static readonly int ZWrite = Shader.PropertyToID("_ZWrite");
        private static PresentationAssets _assets;
        private static bool _loaded;
        private static Material _laserHalo;

        /// <summary>Laser de visée : jaune vif, lisible pour les trois formes courantes de daltonisme
        /// (section 7). Sa couleur est celle de l'asset. Nul si l'asset manque (journalisé une fois).</summary>
        public static Material Laser
        {
            get
            {
                PresentationAssets assets = Assets;
                return assets != null ? assets.Laser : null;
            }
        }

        /// <summary>Halo sombre du laser (<see cref="HudPalette.LaserHalo"/>) : copie du matériau du
        /// laser (URP Unlit), dessinée juste avant les objets opaques (file 1999) sans écrire la
        /// profondeur, donc toujours sous le laser et sous les robots, mais masquée par le décor
        /// comme eux. Nul si l'asset manque.</summary>
        public static Material LaserHalo
        {
            get
            {
                Material laser = Laser;
                if (_laserHalo == null && laser != null)
                {
                    Rgba c = HudPalette.LaserHalo;
                    _laserHalo = new Material(laser) { name = "Robot Laser Halo", renderQueue = 1999 };
                    _laserHalo.SetColor(BaseColor, new Color(c.R, c.G, c.B, c.A));
                    _laserHalo.SetFloat(ZWrite, 0f);
                }

                return _laserHalo;
            }
        }

        private static PresentationAssets Assets
        {
            get
            {
                if (!_loaded)
                {
                    _assets = PresentationAssets.Load();
                    _loaded = true;
                }

                return _assets;
            }
        }

        /// <summary>Métal (URP Lit) teinté.</summary>
        public static Material Metal(Color color)
        {
            PresentationAssets assets = Assets;
            return Tint(assets != null ? assets.Metal : null, color, emissive: false);
        }

        /// <summary>Lumière émissive (URP Lit, <c>_EMISSION</c>) teintée.</summary>
        public static Material Glow(Color color)
        {
            PresentationAssets assets = Assets;
            return Tint(assets != null ? assets.Glow : null, color, emissive: true);
        }

        /// <summary>Une forme sans collisionneur, enfant de <paramref name="parent"/>.</summary>
        public static Transform Shape(PrimitiveType type, Transform parent, Vector3 localPosition, Vector3 localScale, Material material, Quaternion? localRotation = null)
        {
            var shape = new GameObject(type.ToString());
            shape.AddComponent<MeshFilter>().sharedMesh = MeshOf(type);
            shape.AddComponent<MeshRenderer>().sharedMaterial = material;
            Transform transform = shape.transform;
            transform.SetParent(parent, false);
            transform.localPosition = localPosition;
            transform.localRotation = localRotation ?? Quaternion.identity;
            transform.localScale = localScale;
            return transform;
        }

        public static Vector3 ToUnity(System.Numerics.Vector3 v) => new Vector3(v.X, v.Y, v.Z);

        /// <summary>Maillage intégré de la primitive, lu une fois sur un objet témoin inactif (jamais
        /// rendu), détruit aussitôt avec son collisionneur et son matériau par défaut.</summary>
        private static Mesh MeshOf(PrimitiveType type)
        {
            if (!Meshes.TryGetValue(type, out Mesh mesh))
            {
                GameObject probe = GameObject.CreatePrimitive(type);
                probe.SetActive(false);
                mesh = probe.GetComponent<MeshFilter>().sharedMesh;
                Object.Destroy(probe);
                Meshes.Add(type, mesh);
            }

            return mesh;
        }

        private static Material Tint(Material template, Color color, bool emissive)
        {
            if (template == null)
            {
                return null;
            }

            var key = (template.GetInstanceID(), color);
            if (!Tinted.TryGetValue(key, out Material material))
            {
                material = new Material(template) { name = template.name + " " + ColorUtility.ToHtmlStringRGB(color) };
                material.SetColor(BaseColor, color);
                if (emissive)
                {
                    material.SetColor(EmissionColor, color * 2f);
                }

                Tinted.Add(key, material);
            }

            return material;
        }
    }
}
