using UnityEngine;

namespace Game.Presentation
{
    /// <summary>
    /// Formes et matériaux créés par code : aucun asset binaire (brief #12). ÉCRIT SANS ÉDITEUR,
    /// NON COMPILÉ.
    /// </summary>
    /// <remarks>
    /// Occlusion par le décor réel (AR Foundation 6.3.5, documentation « Configure occlusion » :
    /// sur téléphone, c'est <c>ARCameraBackground</c> qui l'applique avec <c>AROcclusionManager</c>) :
    /// les robots doivent être OPAQUES et ÉCRIRE LA PROFONDEUR (file de rendu Geometry, ZWrite).
    /// C'est le réglage par défaut de « Universal Render Pipeline/Lit » (<c>_Surface</c> = 0,
    /// <c>_ZWrite</c> = 1, lus dans Lit.shader de la branche 6000.3/staging de Graphics). En mode
    /// « après les opaques », <c>ARCameraBackground</c> demande la texture de profondeur de la
    /// caméra pour comparer : un matériau transparent ou sans écriture de profondeur ne serait pas
    /// masqué. Le laser (Unlit) est donc opaque lui aussi.
    /// </remarks>
    public static class SceneShapes
    {
        public static readonly Color DarkMetal = new Color(0.16f, 0.17f, 0.19f);
        public static readonly Color Accent = new Color(1f, 0.55f, 0.1f);

        /// <summary>Jaune vif : lisible pour les trois formes courantes de daltonisme (section 7).</summary>
        public static readonly Color Laser = new Color(1f, 0.85f, 0.05f);

        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");

        /// <summary>Une primitive sans collisionneur, enfant de <paramref name="parent"/>. Son matériau
        /// est une copie du matériau par défaut du pipeline (URP Lit), donc présent dans le build.</summary>
        public static Transform Primitive(PrimitiveType type, Transform parent, Vector3 localPosition, Vector3 localScale, Color color, bool emissive = false)
        {
            GameObject shape = GameObject.CreatePrimitive(type);
            Object.Destroy(shape.GetComponent<Collider>());
            Transform transform = shape.transform;
            transform.SetParent(parent, false);
            transform.localPosition = localPosition;
            transform.localScale = localScale;
            Material material = shape.GetComponent<Renderer>().material;
            material.SetColor(BaseColor, color);
            if (emissive)
            {
                // Variante _EMISSION : retirée du build si aucun matériau d'asset ne l'utilise. À vérifier.
                material.EnableKeyword("_EMISSION");
                material.SetColor(EmissionColor, color * 2f);
            }

            return transform;
        }

        public static Vector3 ToUnity(System.Numerics.Vector3 v) => new Vector3(v.X, v.Y, v.Z);
    }
}
