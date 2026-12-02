using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.AR.Coloc
{
    /// <summary>Corrections connues pour un modèle d'appareil (annexe E).</summary>
    public readonly struct DeviceOffset
    {
        public DeviceOffset(Vector3 cameraToScreenCenter, float dpi)
        {
            CameraToScreenCenter = cameraToScreenCenter;
            Dpi = dpi;
        }

        /// <summary>Centre de l'écran vu de la caméra AR, dans les axes de la caméra (X droite
        /// de l'écran, Y haut, Z hors du dos), en mètres.</summary>
        public Vector3 CameraToScreenCenter { get; }

        /// <summary>Densité réelle de l'écran, en points par pouce ; 0 pour garder celle que
        /// déclare le système.</summary>
        public float Dpi { get; }
    }

    /// <summary>
    /// Table par modèle du décalage caméra vers centre de l'écran et des densités mal
    /// déclarées (annexe E), lue depuis <c>DeviceOffsets.json</c> par l'adaptateur Unity. Un
    /// modèle absent reçoit la valeur générique.
    /// </summary>
    public sealed class DeviceOffsetTable
    {
        /// <summary>
        /// Valeur générique : centre de l'écran 5,5 cm sous la caméra, 8 mm derrière (épaisseur
        /// du téléphone), centré en largeur. Estimée sur des téléphones courants (caméra dorsale
        /// en haut, à gauche ou au centre vue de dos) : l'erreur latérale atteint 2 à 3 cm sur
        /// les modèles absents de la table, et se reporte telle quelle sur la translation de la
        /// colocalisation (pas sur son lacet). NON MESURÉE.
        /// </summary>
        public static readonly DeviceOffset Generic = new DeviceOffset(new Vector3(0f, -0.055f, -0.008f), 0f);

        readonly Dictionary<string, DeviceOffset> _models = new Dictionary<string, DeviceOffset>(StringComparer.Ordinal);

        public int Count => _models.Count;

        /// <summary>Ajoute ou remplace un modèle.</summary>
        /// <param name="model">Nom du modèle tel que le rapporte le système (<c>SystemInfo.deviceModel</c>).</param>
        /// <param name="offset">Corrections du modèle.</param>
        /// <exception cref="ArgumentException">Nom vide, décalage non fini ou de plus de 30 cm,
        /// densité non nulle hors du domaine crédible.</exception>
        public void Add(string model, DeviceOffset offset)
        {
            Vector3 o = offset.CameraToScreenCenter;
            if (string.IsNullOrWhiteSpace(model) || !(o.Length() <= 0.3f)
                || (offset.Dpi != 0f && !QrPhysicalSize.IsPlausibleDpi(offset.Dpi)))
            {
                throw new ArgumentException("Entrée de la table des appareils hors domaine : " + model);
            }

            _models[model] = offset;
        }

        /// <summary>Décalage du modèle, ou la valeur générique.</summary>
        public Vector3 CameraToScreenCenter(string model)
        {
            return Find(model, out DeviceOffset found) ? found.CameraToScreenCenter : Generic.CameraToScreenCenter;
        }

        /// <summary>Densité à utiliser : celle de la table si elle en donne une, sinon celle que
        /// déclare le système (à valider par <see cref="QrPhysicalSize.IsPlausibleDpi"/>).</summary>
        public float Dpi(string model, float reportedDpi)
        {
            return Find(model, out DeviceOffset found) && found.Dpi > 0f ? found.Dpi : reportedDpi;
        }

        bool Find(string model, out DeviceOffset found)
        {
            found = Generic;
            return model != null && _models.TryGetValue(model, out found);
        }
    }
}
