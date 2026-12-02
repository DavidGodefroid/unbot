using System;
using System.IO;
using System.Linq;
using UnityEditor;
#if UNITY_ANDROID
using UnityEditor.Android;
#endif

namespace Game.App.Editor
{
    /// <summary>
    /// Déclare le schéma des liens d'escouade <c>unbot://squad/…</c> (ADR 0011, point 1).
    /// iOS : <c>PlayerSettings.iOS.iOSUrlSchemes</c> (lu dans UnityCsReference 6000.3.29f1,
    /// <c>Editor/Mono/PlayerSettingsIOS.bindings.cs</c>), écrit par <see cref="ProjectSetup.Apply"/> et
    /// recopié par Unity dans <c>CFBundleURLTypes</c>. Android : filtre d'intention ajouté au manifeste
    /// du projet Gradle généré (<see cref="DeepLinkManifest"/>).
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ. <c>IPostGenerateGradleAndroidProject</c> (module Android de
    /// l'éditeur, absent de UnityCsReference) et le chemin du manifeste de <c>unityLibrary</c> ne sont
    /// PAS confirmés aux sources.
    /// </summary>
    public static class DeepLinkSetup
    {
        /// <summary>Ajoute le schéma aux schémas iOS existants ; idempotent.</summary>
        public static void ApplyIos()
        {
            string[] schemes = PlayerSettings.iOS.iOSUrlSchemes ?? Array.Empty<string>();
            if (!schemes.Contains(DeepLinkManifest.Scheme, StringComparer.Ordinal))
            {
                PlayerSettings.iOS.iOSUrlSchemes = schemes.Concat(new[] { DeepLinkManifest.Scheme }).ToArray();
            }
        }

        /// <summary>Manifeste du module <c>unityLibrary</c> : <paramref name="unityLibraryPath"/> est le
        /// dossier que Unity passe au rappel de génération du projet Gradle.</summary>
        public static void PatchAndroidManifest(string unityLibraryPath)
        {
            string path = Path.Combine(unityLibraryPath, "src", "main", "AndroidManifest.xml");
            string text = File.ReadAllText(path);
            string patched = DeepLinkManifest.AddToLauncherActivity(text);
            if (!ReferenceEquals(text, patched))
            {
                File.WriteAllText(path, patched);
            }
        }
    }

#if UNITY_ANDROID
    /// <summary>Après la génération du projet Gradle, avant sa compilation.</summary>
    public sealed class DeepLinkGradleHook : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 0;

        public void OnPostGenerateGradleAndroidProject(string path) => DeepLinkSetup.PatchAndroidManifest(path);
    }
#endif
}
