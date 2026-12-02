using System;
using Game.Core.Balance;
using Game.Core.Contracts;
using UnityEngine;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace Game.App
{
    /// <summary>Version acceptée de l'avertissement, dans PlayerPrefs. ÉCRIT SANS ÉDITEUR, NON COMPILÉ.</summary>
    public sealed class PlayerPrefsAppStore : IKeyValueStore
    {
        public bool TryRead(string key, out string value)
        {
            value = PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null;
            return value != null;
        }

        public void Write(string key, string value)
        {
            PlayerPrefs.SetString(key, value);
            PlayerPrefs.Save();
        }
    }

    /// <summary>
    /// Permission caméra. Android : <c>UnityEngine.Android.Permission</c> (Camera,
    /// HasUserAuthorizedPermission, RequestUserPermission avec PermissionCallbacks) ; iOS et éditeur :
    /// <c>Application.HasUserAuthorization</c> / <c>RequestUserAuthorization(UserAuthorization.WebCam)</c>.
    /// Signatures lues dans UnityCsReference 6000.3.29f1 (Modules/AndroidJNI/AndroidPermissions.cs,
    /// Runtime/Export/Application/Application.bindings.cs). ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// </summary>
    public static class CameraPermission
    {
        public static bool IsGranted()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return Permission.HasUserAuthorizedPermission(Permission.Camera);
#else
            return Application.HasUserAuthorization(UserAuthorization.WebCam);
#endif
        }

        /// <summary>Demande système ; <paramref name="done"/> reçoit la réponse sur le thread principal.</summary>
        public static void Request(MonoBehaviour host, Action<bool> done)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += _ => done(true);
            callbacks.PermissionDenied += _ => done(false);
            callbacks.PermissionDeniedAndDontAskAgain += _ => done(false);
            Permission.RequestUserPermission(Permission.Camera, callbacks);
#else
            AsyncOperation request = Application.RequestUserAuthorization(UserAuthorization.WebCam);
            request.completed += _ => done(IsGranted());
#endif
        }

        /// <summary>Réglages de l'application. iOS : schéma <c>app-settings:</c> ; Android : pas d'API
        /// Unity directe (intent à écrire), le texte de l'écran guide le joueur. Non confirmé.</summary>
        public static void OpenSettings()
        {
#if UNITY_IOS && !UNITY_EDITOR
            Application.OpenURL("app-settings:");
#endif
        }
    }

    /// <summary>
    /// <c>balance/*.json</c> embarqués : copiés dans <c>Resources/Balance/</c> par
    /// <c>Editor/BalanceSync</c> (fichiers ignorés par Git), lus ici. ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// </summary>
    public static class BalanceResources
    {
        public const string Folder = "Balance";

        public static BalanceConfig Load()
        {
            return BalanceLoader.Load(file =>
            {
                var asset = Resources.Load<TextAsset>(Folder + "/" + System.IO.Path.GetFileNameWithoutExtension(file));
                if (asset == null)
                {
                    throw new InvalidOperationException($"Réglage absent du build : {file}. Lancer Unbot > Synchroniser balance/.");
                }

                return asset.text;
            });
        }
    }

#if UNBOT_AR_WORLD
    /// <summary>Adaptateur de <c>Game.AR.ArWorld</c> (pile #11). Compilé seulement avec le symbole
    /// <c>UNBOT_AR_WORLD</c>, à définir une fois <c>ArWorld</c> fusionné. NON COMPILÉ.</summary>
    public sealed class ArWorldSource : IArWorldSource
    {
        private readonly Game.AR.ArWorld _world;

        public ArWorldSource(Game.AR.ArWorld world) => _world = world;

        public bool IsReady => _world.Geometry != null && _world.PlayerPose != null && _world.Frame.HasFloor;

        public IWorldGeometry Geometry => _world.Geometry;

        public IPlayerPose Pose => _world.PlayerPose;

        public DeviceTier Tier => _world.TryGetDeviceTier(out DeviceTier tier) ? tier : DeviceTier.C;

        public System.Numerics.Vector3 ToScene(System.Numerics.Vector3 game) => _world.Frame.ToSession(game);
    }
#endif
}
