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

    /// <summary>Réponse à la demande système de la caméra.</summary>
    public enum CameraAnswer
    {
        None = 0,
        Granted = 1,
        Denied = 2,

        /// <summary>Fenêtre fermée sans réponse (Android) : la demande peut être refaite.</summary>
        Dismissed = 3,
    }

    /// <summary>
    /// Permission caméra. Android : <c>UnityEngine.Android.Permission</c> (<c>Camera</c>,
    /// <c>HasUserAuthorizedPermission</c>, <c>RequestUserPermission</c> avec
    /// <c>PermissionCallbacks</c>). <c>PermissionDeniedAndDontAskAgain</c> est obsolète en 6000.3
    /// (« Unreliable… use PermissionDenied event ») : sans abonné, Unity renvoie ce cas vers
    /// <c>PermissionDenied</c>. <c>PermissionRequestDismissed</c> est géré. iOS et éditeur :
    /// <c>Application.HasUserAuthorization</c> / <c>RequestUserAuthorization(UserAuthorization.WebCam)</c>.
    /// Lu dans UnityCsReference 6000.3.29f1 (<c>Modules/AndroidJNI/AndroidPermissions.cs</c>,
    /// <c>Runtime/Export/Application/Application.bindings.cs</c>). Le fil d'exécution des rappels
    /// Android n'y est pas lisible : la réponse est seulement déposée, et lue dans <c>Update</c>.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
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

        /// <summary>Demande système ; <paramref name="done"/> reçoit la réponse, sur un fil quelconque.</summary>
        public static void Request(Action<CameraAnswer> done)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += _ => done(CameraAnswer.Granted);
            callbacks.PermissionDenied += _ => done(CameraAnswer.Denied);
            callbacks.PermissionRequestDismissed += _ => done(CameraAnswer.Dismissed);
            Permission.RequestUserPermission(Permission.Camera, callbacks);
#else
            AsyncOperation request = Application.RequestUserAuthorization(UserAuthorization.WebCam);
            request.completed += _ => done(IsGranted() ? CameraAnswer.Granted : CameraAnswer.Denied);
#endif
        }

        /// <summary>
        /// Réglages de l'application. Android : intent <c>android.settings.APPLICATION_DETAILS_SETTINGS</c>
        /// sur <c>package:&lt;nom du paquet&gt;</c>, lancé par l'activité courante
        /// (<c>AndroidApplication.currentActivity</c>, objet possédé par Unity, jamais libéré ici ;
        /// <c>AndroidJavaObject</c>, <c>AndroidJavaClass</c>, <c>Call</c>, <c>CallStatic</c> lus dans
        /// <c>Modules/AndroidJNI/AndroidApplication.bindings.cs</c> et <c>AndroidJava.cs</c>). Non
        /// confirmé : le constructeur <c>Intent(String, Uri)</c> est cherché par la réflexion Java de
        /// Unity avec le type concret de l'<c>Uri</c> ; en cas d'échec, l'erreur est journalisée et
        /// le texte de l'écran guide le joueur. iOS : schéma <c>app-settings:</c>.
        /// </summary>
        public static void OpenSettings()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                AndroidJavaObject activity = AndroidApplication.currentActivity;
                string package = activity.Call<string>("getPackageName");
                using (var uriClass = new AndroidJavaClass("android.net.Uri"))
                using (AndroidJavaObject uri = uriClass.CallStatic<AndroidJavaObject>("parse", "package:" + package))
                using (var intent = new AndroidJavaObject("android.content.Intent", "android.settings.APPLICATION_DETAILS_SETTINGS", uri))
                {
                    activity.Call("startActivity", intent);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("Réglages de l'application non ouverts : " + exception.Message);
            }
#elif UNITY_IOS && !UNITY_EDITOR
            Application.OpenURL("app-settings:");
#endif
        }
    }

    /// <summary>
    /// <c>balance/*.json</c> embarqués : copiés dans <c>Generated/Resources/Balance/</c> par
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
}
