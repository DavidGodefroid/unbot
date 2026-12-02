using System;
using System.IO;
using Game.Core.Balance;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Game.App.Editor
{
    /// <summary>
    /// Copie <c>balance/*.json</c> (racine du dépôt, lue aussi par <c>core/</c> et <c>server/</c>)
    /// vers <c>Assets/Game/App/Generated/Resources/Balance/</c>, à l'ouverture de l'éditeur, avant chaque build
    /// et par le menu. Les copies sont ignorées par Git (<c>client/.gitignore</c>) : une seule source.
    /// Une CI neuve n'a pas ces copies et l'ouverture en mode batch ne garantit pas que l'appel
    /// différé passe avant les tests : la CI lance <c>-executeMethod Game.App.Editor.BalanceSync.SyncOrFail</c>
    /// avant les tests PlayMode (sinon <c>AppBootstrap</c> journalise « Réglage absent du build »).
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </summary>
    [InitializeOnLoad]
    public sealed class BalanceSync : IPreprocessBuildWithReport
    {
        /// <summary>Dossier des copies, entièrement généré et ignoré par Git avec son <c>.meta</c> et ceux
        /// de ses sous-dossiers : aucun <c>.meta</c> orphelin dans l'arbre de travail.</summary>
        public const string Target = "Assets/Game/App/Generated/Resources/Balance";

        /// <summary>Fichiers que <c>BalanceLoader</c> lit : chacun doit être copié.</summary>
        public static readonly string[] Files =
        {
            BalanceLoader.PlayerFile,
            BalanceLoader.WeaponsFile,
            BalanceLoader.RobotsFile,
            BalanceLoader.SpawnFile,
            BalanceLoader.PickupsFile,
            BalanceLoader.ProgressionFile,
            BalanceLoader.SafetyFile,
        };

        static BalanceSync()
        {
            EditorApplication.delayCall += () => Sync();
        }

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (Sync() < Files.Length)
            {
                throw new BuildFailedException("balance/ incomplet : le build n'aurait pas tous ses réglages (voir la console).");
            }
        }

        /// <summary>Pour la CI (<c>-executeMethod</c>) : lève une exception, donc un code de sortie non
        /// nul, si un fichier manque.</summary>
        public static void SyncOrFail()
        {
            int copied = Sync();
            if (copied < Files.Length)
            {
                throw new InvalidOperationException($"BalanceSync : {copied} fichier(s) sur {Files.Length} copiés (voir la console).");
            }
        }

        /// <summary>Rend le nombre de fichiers attendus effectivement copiés ; journalise chaque absent.</summary>
        [MenuItem("Unbot/Synchroniser balance/")]
        public static int Sync()
        {
            string source = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "balance"));
            if (!Directory.Exists(source))
            {
                Debug.LogError("BalanceSync : dossier balance/ absent : " + source);
                return 0;
            }

            string target = Path.GetFullPath(Path.Combine(Application.dataPath, "..", Target));
            Directory.CreateDirectory(target);
            int copied = 0;
            foreach (string file in Files)
            {
                string from = Path.Combine(source, file);
                if (!File.Exists(from))
                {
                    Debug.LogError($"BalanceSync : réglage absent : {from}");
                    continue;
                }

                File.Copy(from, Path.Combine(target, file), overwrite: true);
                copied++;
            }

            AssetDatabase.Refresh();
            return copied;
        }
    }
}
