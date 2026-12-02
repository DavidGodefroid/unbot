using System;
using System.Collections.Generic;
using Game.AR.Coloc;
using UnityEngine;

namespace Game.AR
{
    /// <summary>
    /// Lit <c>Resources/DeviceOffsets.json</c> (annexe E) dans une <see cref="DeviceOffsetTable"/>.
    /// Le fichier est sous un dossier <c>Resources/</c> : il est inclus dans le build et chargé
    /// par <see cref="Load"/>, sans référence à poser dans une scène. La logique de repli
    /// (fichier absent ou illisible, entrée invalide : valeur générique) est dans
    /// <see cref="DeviceOffsetSource"/>, testée hors Unity.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. <c>Resources.Load&lt;TextAsset&gt;(chemin)</c> prend un
    /// chemin sans extension, relatif à un dossier <c>Resources</c>, et rend <c>null</c> si rien
    /// ne correspond. <c>JsonUtility</c> remplit les champs publics d'une classe
    /// <c>[Serializable]</c> ; un champ absent garde sa valeur par défaut ; un texte qui n'est pas
    /// du JSON lève <c>ArgumentException</c>.</para>
    /// </summary>
    public static class DeviceOffsetsLoader
    {
        [Serializable]
        sealed class File
        {
            public Entry[] models = Array.Empty<Entry>();
        }

        [Serializable]
        sealed class Entry
        {
            public string model = string.Empty;
            public float[] cameraToScreenCenter = Array.Empty<float>();
            public float dpi;
        }

        /// <summary>Table du fichier embarqué ; valeur générique pour tous les modèles s'il manque.</summary>
        public static DeviceOffsetTable Load()
        {
            var asset = Resources.Load<TextAsset>(DeviceOffsetSource.ResourcePath);
            // Pas de « ?. » sur un objet Unity : un asset détruit n'est pas un vrai null.
            string text = asset ? asset.text : null;
            return DeviceOffsetSource.Load(text, ParseEntries, Debug.LogWarning);
        }

        /// <summary>Table lue depuis le texte du fichier. Une entrée invalide est ignorée et
        /// signalée dans le journal ; le modèle garde alors la valeur générique.</summary>
        public static DeviceOffsetTable Parse(string json)
        {
            return DeviceOffsetSource.Load(json ?? string.Empty, ParseEntries, Debug.LogWarning);
        }

        static IReadOnlyList<DeviceOffsetEntry> ParseEntries(string json)
        {
            File file = JsonUtility.FromJson<File>(json);
            if (file?.models == null)
            {
                return null;
            }

            var entries = new DeviceOffsetEntry[file.models.Length];
            for (int i = 0; i < entries.Length; i++)
            {
                Entry e = file.models[i];
                entries[i] = e == null ? default : new DeviceOffsetEntry(e.model, e.cameraToScreenCenter, e.dpi);
            }

            return entries;
        }
    }
}
