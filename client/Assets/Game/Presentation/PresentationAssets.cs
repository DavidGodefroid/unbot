using UnityEngine;

namespace Game.Presentation
{
    /// <summary>
    /// Matériaux des formes simples, en assets texte (<c>Materials/*.mat</c>) qui référencent les
    /// shaders URP Lit et Unlit par leur GUID : l'asset de configuration est dans un dossier
    /// <c>Resources/</c>, donc embarqué dans le build avec ses matériaux, leurs shaders et la variante
    /// <c>_EMISSION</c>. Hors éditeur, URP ne fournit aucun matériau par défaut et
    /// <c>Shader.Find</c> peut rendre <c>null</c> : rien ici n'y a recours.
    /// Les trois matériaux sont opaques et écrivent la profondeur (<c>_Surface</c> 0, <c>_ZWrite</c> 1,
    /// file 2000) : condition de l'occlusion par le décor réel.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// </summary>
    [CreateAssetMenu(menuName = "Unbot/Presentation Assets")]
    public sealed class PresentationAssets : ScriptableObject
    {
        /// <summary>Nom de l'asset dans <c>Resources/</c>.</summary>
        public const string ResourceName = "PresentationAssets";

        private static bool _reported;

        [SerializeField] private Material _metal;
        [SerializeField] private Material _glow;
        [SerializeField] private Material _laser;

        /// <summary>URP Lit, métal sombre.</summary>
        public Material Metal => _metal;

        /// <summary>URP Lit avec émission (<c>_EMISSION</c>) : œil, point faible, objets.</summary>
        public Material Glow => _glow;

        /// <summary>URP Unlit : laser de visée.</summary>
        public Material Laser => _laser;

        /// <summary>Vrai si les trois matériaux sont présents.</summary>
        public bool IsComplete => _metal != null && _glow != null && _laser != null;

        /// <summary>Charge l'asset. Absent ou incomplet : un seul message d'erreur pour toute la
        /// partie, et <c>null</c> ou un asset incomplet en retour (les vues dessinent alors sans
        /// matériau, en magenta, mais ne lèvent pas d'exception).</summary>
        public static PresentationAssets Load()
        {
            PresentationAssets assets = Resources.Load<PresentationAssets>(ResourceName);
            if ((assets == null || !assets.IsComplete) && !_reported)
            {
                _reported = true;
                Debug.LogError($"Matériaux de présentation absents ou incomplets : Resources/{ResourceName}.asset (Game.Presentation).");
            }

            return assets;
        }
    }
}
