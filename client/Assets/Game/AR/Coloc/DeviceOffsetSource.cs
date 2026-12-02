using System;
using System.Collections.Generic;
using System.Numerics;

namespace Game.AR.Coloc
{
    /// <summary>Une entrée de <c>DeviceOffsets.json</c>, telle que l'a lue le décodeur JSON.</summary>
    public readonly struct DeviceOffsetEntry
    {
        public DeviceOffsetEntry(string model, float[] cameraToScreenCenter, float dpi)
        {
            Model = model;
            CameraToScreenCenter = cameraToScreenCenter;
            Dpi = dpi;
        }

        public string Model { get; }

        /// <summary>Trois valeurs attendues (X, Y, Z), en mètres.</summary>
        public float[] CameraToScreenCenter { get; }

        public float Dpi { get; }
    }

    /// <summary>
    /// Chargement de la table des appareils (annexe E) : <c>Resources/DeviceOffsets.json</c>,
    /// lu par <c>Resources.Load&lt;TextAsset&gt;(<see cref="ResourcePath"/>)</c> dans l'adaptateur
    /// Unity, qui fournit aussi le décodeur JSON. Rien ne fait échouer le chargement : fichier
    /// absent ou illisible, la table est vide et chaque modèle reçoit la valeur générique
    /// (<see cref="DeviceOffsetTable.Generic"/>) ; une entrée invalide est ignorée seule. Chaque
    /// repli est signalé par <c>warn</c>.
    /// </summary>
    public static class DeviceOffsetSource
    {
        /// <summary>Chemin de la ressource, sans extension, sous un dossier <c>Resources/</c>.</summary>
        public const string ResourcePath = "DeviceOffsets";

        /// <param name="text">Texte du fichier ; <c>null</c> si la ressource est absente.</param>
        /// <param name="parse">Décodeur JSON ; peut lever <see cref="ArgumentException"/> ou
        /// <see cref="FormatException"/> sur un texte illisible.</param>
        /// <param name="warn">Reçoit chaque repli sur la valeur générique.</param>
        public static DeviceOffsetTable Load(string text, Func<string, IReadOnlyList<DeviceOffsetEntry>> parse, Action<string> warn)
        {
            if (parse == null)
            {
                throw new ArgumentNullException(nameof(parse));
            }

            warn = warn ?? (_ => { });
            var table = new DeviceOffsetTable();
            if (text == null)
            {
                warn(ResourcePath + ".json absent des ressources : valeur générique pour tous les modèles.");
                return table;
            }

            IReadOnlyList<DeviceOffsetEntry> entries;
            try
            {
                entries = string.IsNullOrWhiteSpace(text) ? null : parse(text);
            }
            catch (Exception e) when (e is ArgumentException || e is FormatException)
            {
                warn(ResourcePath + ".json illisible (" + e.Message + ") : valeur générique pour tous les modèles.");
                return table;
            }

            if (entries == null)
            {
                warn(ResourcePath + ".json vide : valeur générique pour tous les modèles.");
                return table;
            }

            foreach (DeviceOffsetEntry entry in entries)
            {
                float[] o = entry.CameraToScreenCenter;
                if (o == null || o.Length != 3)
                {
                    warn(ResourcePath + ".json : entrée ignorée (" + entry.Model + ") : cameraToScreenCenter doit avoir trois valeurs.");
                    continue;
                }

                try
                {
                    table.Add(entry.Model, new DeviceOffset(new Vector3(o[0], o[1], o[2]), entry.Dpi));
                }
                catch (ArgumentException e)
                {
                    warn(ResourcePath + ".json : entrée ignorée (" + entry.Model + ") : " + e.Message);
                }
            }

            return table;
        }
    }
}
