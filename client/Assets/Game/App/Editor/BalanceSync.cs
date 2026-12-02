using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Game.App.Editor
{
    /// <summary>
    /// Copie <c>balance/*.json</c> (racine du dépôt, lue aussi par <c>core/</c> et <c>server/</c>)
    /// vers <c>Assets/Game/App/Resources/Balance/</c>, à l'ouverture de l'éditeur, avant chaque build
    /// et par le menu. Les copies sont ignorées par Git (<c>client/.gitignore</c>) : une seule source.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </summary>
    [InitializeOnLoad]
    public sealed class BalanceSync : IPreprocessBuildWithReport
    {
        public const string Target = "Assets/Game/App/Resources/Balance";

        static BalanceSync()
        {
            EditorApplication.delayCall += () => Sync();
        }

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (Sync() == 0)
            {
                throw new BuildFailedException("balance/*.json introuvable : le build n'aurait aucun réglage.");
            }
        }

        /// <summary>Rend le nombre de fichiers copiés.</summary>
        [MenuItem("Unbot/Synchroniser balance/")]
        public static int Sync()
        {
            string source = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "balance"));
            if (!Directory.Exists(source))
            {
                Debug.LogError("BalanceSync : dossier absent : " + source);
                return 0;
            }

            string target = Path.GetFullPath(Path.Combine(Application.dataPath, "..", Target));
            Directory.CreateDirectory(target);
            int copied = 0;
            foreach (string file in Directory.GetFiles(source, "*.json"))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
                copied++;
            }

            AssetDatabase.Refresh();
            return copied;
        }
    }
}
