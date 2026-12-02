using System;
using Game.AR.Tracking;
using Game.AR.World;
using Game.Core.Contracts;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace Game.AR
{
    /// <summary>
    /// <see cref="IPlayerPose"/> du jeu réel : la caméra AR, dans le repère du jeu (y = 0 au
    /// sol détecté, par <see cref="FloorFrame"/>).
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Lu dans les sources 6.3.5 :
    /// <c>ARSession.state</c> ne vaut <c>SessionTracking</c> que si le suivi du sous-système de
    /// session est complet (<c>TrackingState.Tracking</c>) ; un suivi limité ou perdu le ramène
    /// à <c>SessionInitializing</c>. C'est donc à la fois l'état de la session et celui du suivi
    /// de la caméra. La luminosité vient de <c>ARCameraFrameEventArgs.lightEstimation</c>
    /// (<c>averageBrightness</c>, nulle si la plateforme n'en donne pas), reçue par
    /// <c>ARCameraManager.frameReceived</c> ; il faut l'avoir demandée
    /// (<c>requestedLightEstimation</c>, fait par <see cref="ArRig"/>). L'image de la caméra
    /// n'est ni lue ni gardée : seules cette valeur et l'horodatage de l'image sont utilisés.</para>
    /// <para>Vitesse (ADR 0004, risques ajoutés) : chaque pose est datée par l'horodatage de la
    /// dernière image caméra reçue (<c>ARCameraFrameEventArgs.timestampNs</c>, <c>long?</c> en
    /// 6.3.5, rempli si <c>XRCameraFrame.TryGetTimestamp</c> réussit), et une pose dont
    /// l'horodatage n'a pas changé est ignorée (<see cref="VelocityEstimator.AddFrame"/>) : un
    /// rendu à 60 Hz sur une caméra à 30 Hz ne fait plus chuter la vitesse. L'ordre est sûr :
    /// <c>ARCameraManager</c> (ordre <c>ARUpdateOrder.k_CameraManager</c>, avant tout script
    /// d'ordre 0) lève <c>frameReceived</c> avant <c>ArWorld.Update</c>. NON VÉRIFIÉ : que la
    /// transformation de la caméra, posée par le pilote de pose, change à la même image que
    /// l'horodatage. Sans horodatage, la pose est datée par le rendu, comme avant.</para>
    /// </summary>
    public sealed class ArPlayerPose : IPlayerPose, IDisposable
    {
        readonly Transform _camera;
        readonly ARCameraManager _cameraManager;
        readonly FloorFrame _frame;
        readonly VelocityEstimator _velocity;
        readonly LightGate _light;
        readonly Action<ARCameraFrameEventArgs> _onFrame;
        System.Numerics.Vector3 _sessionPosition;
        System.Numerics.Quaternion _rotation = System.Numerics.Quaternion.Identity;
        long? _frameTimestampNs;

        /// <param name="cameraManager">Gestionnaire de la caméra AR ; sa transformation est la pose.</param>
        /// <param name="frame">Passage du repère de la session à celui du jeu.</param>
        /// <param name="settings">Réglages ; <c>null</c> pour les valeurs par défaut.</param>
        public ArPlayerPose(ARCameraManager cameraManager, FloorFrame frame, PoseSettings settings = null)
        {
            _cameraManager = cameraManager;
            _camera = cameraManager.transform;
            _frame = frame;
            _velocity = new VelocityEstimator(settings);
            _light = new LightGate(settings);
            _onFrame = OnFrame;
            _cameraManager.frameReceived += _onFrame;
        }

        /// <inheritdoc />
        public bool IsTracking { get; private set; }

        /// <inheritdoc />
        public bool IsLightSufficient => _light.IsSufficient;

        /// <summary>Position de la caméra dans le repère de la session.</summary>
        public System.Numerics.Vector3 SessionPosition => _sessionPosition;

        /// <inheritdoc />
        public System.Numerics.Vector3 Position => _frame.ToGame(_sessionPosition);

        /// <inheritdoc />
        public System.Numerics.Quaternion Rotation => _rotation;

        /// <inheritdoc />
        /// <remarks>Lissée sur une fenêtre courte ; nulle quand le suivi est perdu.</remarks>
        public System.Numerics.Vector3 Velocity => _velocity.Velocity;

        /// <summary>À appeler une fois par image, avant la simulation.</summary>
        /// <param name="time">Temps de l'image de rendu, en secondes, insensible à la mise en
        /// pause du jeu. Ne date la pose que si la caméra ne donne pas d'horodatage.</param>
        public void Tick(double time)
        {
            IsTracking = ARSession.state == ARSessionState.SessionTracking;
            Vector3 p = _camera.position;
            Quaternion q = _camera.rotation;
            _sessionPosition = new System.Numerics.Vector3(p.x, p.y, p.z);
            _rotation = new System.Numerics.Quaternion(q.x, q.y, q.z, q.w);
            if (IsTracking && _frameTimestampNs.HasValue)
            {
                _velocity.AddFrame(_sessionPosition, _frameTimestampNs.Value);
            }
            else if (IsTracking)
            {
                _velocity.Add(_sessionPosition, time);
            }
            else
            {
                _velocity.Reset();
            }
        }

        /// <summary>Se désabonne de la caméra. Peut être appelé plusieurs fois.</summary>
        public void Dispose()
        {
            if (_cameraManager != null)
            {
                _cameraManager.frameReceived -= _onFrame;
            }
        }

        void OnFrame(ARCameraFrameEventArgs frame)
        {
            _light.Update(frame.lightEstimation.averageBrightness);
            _frameTimestampNs = frame.timestampNs;
        }
    }
}
