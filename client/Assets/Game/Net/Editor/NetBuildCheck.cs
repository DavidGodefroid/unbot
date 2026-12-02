using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Game.Net.Editor
{
    /// <summary>
    /// Fait échouer un build de release (sans l'option « Development Build ») si un asset
    /// <see cref="NakamaConfig"/> du projet ne convient pas : hôte vide, serveur distant en clair,
    /// clé de serveur de développement. La règle est la fonction pure
    /// <see cref="NakamaReleaseCheck.Problems"/>, testée hors Unity.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ : <c>IPreprocessBuildWithReport</c>,
    /// <c>BuildReport.summary.options</c>, <c>BuildFailedException</c> et <c>AssetDatabase</c> sont
    /// utilisés de mémoire, la documentation de Unity 6000.3 n'ayant pas pu être relue.
    /// </summary>
    public sealed class NetBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if ((report.summary.options & BuildOptions.Development) != 0)
            {
                return;
            }

            string[] guids = AssetDatabase.FindAssets("t:" + nameof(NakamaConfig));
            if (guids.Length == 0)
            {
                Debug.LogWarning("NetBuildCheck : aucun asset NakamaConfig dans le projet, adresse du serveur non vérifiée.");
                return;
            }

            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var config = AssetDatabase.LoadAssetAtPath<NakamaConfig>(path);
                IReadOnlyList<string> problems = config == null ? new[] { "asset illisible" } : config.ReleaseProblems();
                if (problems.Count > 0)
                {
                    throw new BuildFailedException("Build de release refusé, " + path + " : " + string.Join(" ; ", problems) + ".");
                }
            }
        }
    }
}
