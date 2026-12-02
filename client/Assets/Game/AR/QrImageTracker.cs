using System;
using Game.AR.Coloc;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Game.AR
{
    /// <summary>
    /// Côté nouveau joueur : enregistre le QR code de l'hôte dans une bibliothèque d'images de
    /// référence mutable et rend la pose du code suivi (section 5, étape 4). Le nouveau joueur
    /// connaît déjà le contenu du code (identifiant de match et jeton, voir le README) : il
    /// régénère le même motif (<c>QrPayload.TryCreateCode</c>, masque 0, ADR 0011). Aucune
    /// image caméra n'est lue, copiée ni transmise : AR Foundation ne rend que la pose et la
    /// taille de l'image suivie.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Lu dans les sources d'AR Foundation 6.3.5 :
    /// <c>ARTrackedImageManager</c> se désactive s'il est activé sans bibliothèque
    /// (<c>OnBeforeStart</c>), d'où l'ordre « bibliothèque puis activation » ;
    /// <c>CreateRuntimeLibrary()</c> sans argument rend une bibliothèque vide, mutable si la
    /// plateforme le permet (ARKit et ARCore : oui), et lève <c>NotSupportedException</c> sans
    /// sous-système de suivi d'images (<c>ARTrackedImageManager.cs</c>, lignes 93 à 101) ;
    /// <c>ScheduleAddImageWithValidationJob</c>
    /// exige <c>ARSession.state</c> au moins <c>Ready</c> et une texture lisible, copie ses
    /// octets, et prend la largeur physique en mètres (exigée par ARKit, facultative pour
    /// ARCore) ; <c>ARTrackedImage.pose</c> est relative à l'origine XR (le repère de la
    /// session) ; <c>trackingState</c> vaut <c>Tracking</c> quand le code est vraiment suivi,
    /// <c>Limited</c> quand il sort du champ.</para>
    /// </summary>
    public sealed class QrImageTracker : IDisposable
    {
        /// <summary>Côté minimal de l'image de référence, en pixels. ARCore recommande au moins
        /// 300 pixels (documentation Google, non relue ici). NON CONFIRMÉ.</summary>
        public const int MinReferencePixels = 320;

        const string ImageName = "unbot-squad-qr";

        readonly ARTrackedImageManager _manager;
        Texture2D _texture;
        AddReferenceImageJobState _job;
        bool _fresh;
        Pose _pose;

        public QrImageTracker(ARTrackedImageManager manager)
        {
            _manager = manager;
            _manager.trackablesChanged.AddListener(OnChanged);
        }

        /// <summary>Vrai une fois l'image ajoutée à la bibliothèque.</summary>
        public bool IsReady => _texture != null && _job.status.IsSuccess();

        /// <summary>Vrai si l'ajout a échoué (image refusée par la plateforme).</summary>
        public bool HasFailed => _texture != null && _job.status.IsError();

        /// <summary>
        /// Enregistre le code. Faux s'il faut réessayer plus tard (session AR pas prête, taille
        /// encore inconnue) ou si la plateforme n'a pas de suivi d'images ou pas de bibliothèque
        /// mutable ; l'état activé du gestionnaire est alors rendu tel quel.
        /// </summary>
        /// <param name="code">Code à suivre, le même que celui qu'affiche l'hôte.</param>
        /// <param name="widthMetres">Côté physique du code affiché, zone blanche comprise :
        /// <c>ColocalizationSession.QrSideMetres</c>, connu au premier échantillon de l'hôte
        /// (ADR 0011, point 3). À réenregistrer s'il change.</param>
        public bool TryRegister(QrCode code, float widthMetres)
        {
            if (code == null || ARSession.state < ARSessionState.Ready || !(widthMetres > 0f) || float.IsInfinity(widthMetres))
            {
                return false;
            }

            bool wasEnabled = _manager.enabled;
            _manager.enabled = false;
            RuntimeReferenceImageLibrary library;
            try
            {
                library = _manager.CreateRuntimeLibrary();
            }
            catch (NotSupportedException)
            {
                library = null;
            }

            if (!(library is MutableRuntimeReferenceImageLibrary mutable))
            {
                _manager.enabled = wasEnabled;
                return false;
            }

            int perModule = Mathf.CeilToInt((float)MinReferencePixels / QrTexture.Modules(code));
            TextureFormat format = mutable.IsTextureFormatSupported(TextureFormat.R8) ? TextureFormat.R8 : TextureFormat.RGBA32;
            DestroyTexture();
            _texture = QrTexture.Create(code, perModule, format);
            _job = mutable.ScheduleAddImageWithValidationJob(_texture, ImageName, widthMetres);
            _manager.referenceLibrary = mutable;
            _manager.requestedMaxNumberOfMovingImages = 1;
            _manager.enabled = true;
            _fresh = false;
            return true;
        }

        /// <summary>
        /// Pose du code dans le repère de la session, si AR Foundation l'a mise à jour en état
        /// <c>Tracking</c> depuis l'appel précédent. Une seule observation par mise à jour.
        /// </summary>
        public bool TryTakeObservation(out Game.Core.Contracts.Pose sessionPose)
        {
            sessionPose = new Game.Core.Contracts.Pose(
                new System.Numerics.Vector3(_pose.position.x, _pose.position.y, _pose.position.z),
                new System.Numerics.Quaternion(_pose.rotation.x, _pose.rotation.y, _pose.rotation.z, _pose.rotation.w));
            bool fresh = _fresh;
            _fresh = false;
            return fresh;
        }

        public void Dispose()
        {
            if (_manager != null)
            {
                _manager.trackablesChanged.RemoveListener(OnChanged);
                _manager.enabled = false;
            }

            // Le travail d'ajout lit sa propre copie des octets : la texture peut partir.
            DestroyTexture();
        }

        void OnChanged(ARTrackablesChangedEventArgs<ARTrackedImage> changes)
        {
            foreach (ARTrackedImage image in changes.added)
            {
                Observe(image);
            }

            foreach (ARTrackedImage image in changes.updated)
            {
                Observe(image);
            }
        }

        void Observe(ARTrackedImage image)
        {
            if (image.referenceImage.name == ImageName && image.trackingState == TrackingState.Tracking)
            {
                _pose = image.pose;
                _fresh = true;
            }
        }

        void DestroyTexture()
        {
            if (_texture != null)
            {
                UnityEngine.Object.Destroy(_texture);
                _texture = null;
            }
        }
    }
}
