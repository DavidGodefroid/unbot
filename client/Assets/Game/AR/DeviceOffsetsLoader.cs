using System;
using Game.AR.Coloc;
using UnityEngine;

namespace Game.AR
{
    /// <summary>
    /// Lit <c>DeviceOffsets.json</c> (annexe E) dans une <see cref="DeviceOffsetTable"/>. Le
    /// fichier est un <c>TextAsset</c> : il faut que la composition (<c>Game.App</c>) le
    /// référence ou le charge, ce qui n'est pas encore fait (README, Colocalisation).
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. <c>JsonUtility</c> remplit les champs publics
    /// d'une classe <c>[Serializable]</c> ; un champ absent garde sa valeur par défaut.</para>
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

        /// <summary>Table lue depuis le texte du fichier. Une entrée invalide est ignorée et
        /// signalée dans le journal ; le modèle garde alors la valeur générique.</summary>
        public static DeviceOffsetTable Parse(string json)
        {
            var table = new DeviceOffsetTable();
            File file = string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<File>(json);
            if (file?.models == null)
            {
                return table;
            }

            foreach (Entry entry in file.models)
            {
                try
                {
                    float[] o = entry.cameraToScreenCenter;
                    if (o == null || o.Length != 3)
                    {
                        throw new ArgumentException("cameraToScreenCenter doit avoir trois valeurs.");
                    }

                    table.Add(entry.model, new DeviceOffset(new System.Numerics.Vector3(o[0], o[1], o[2]), entry.dpi));
                }
                catch (ArgumentException e)
                {
                    Debug.LogWarning("DeviceOffsets.json : entrée ignorée (" + entry.model + ") : " + e.Message);
                }
            }

            return table;
        }
    }
}
