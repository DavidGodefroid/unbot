using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.Coloc
{
    /// <summary>
    /// Côté hôte de la colocalisation (section 5, étapes 2, 3 et 5). Son repère est celui de
    /// l'escouade : comme <see cref="IColocalizationProvider"/>, c'est l'identité. Pendant
    /// l'affichage du code, il publie la pose du code une fois par
    /// <see cref="ColocalizationSettings.HostSendInterval"/> en moyenne, avec l'immobilité donnée par
    /// l'accéléromètre.
    /// </summary>
    public sealed class HostColocalization : IColocalizationProvider
    {
        readonly IColocalizationLink _link;
        readonly ColocalizationSettings _settings;
        double _nextSend = double.NegativeInfinity;

        /// <param name="link">Envoi de la pose du code.</param>
        /// <param name="stillness">Détecteur nourri par l'accéléromètre ; <c>null</c> pour un
        /// détecteur aux valeurs par défaut.</param>
        /// <param name="settings">Réglages ; <c>null</c> pour les valeurs par défaut.</param>
        public HostColocalization(IColocalizationLink link, StillnessDetector stillness = null, ColocalizationSettings settings = null)
        {
            _link = link ?? throw new ArgumentNullException(nameof(link));
            Stillness = stillness ?? new StillnessDetector();
            _settings = (settings ?? new ColocalizationSettings()).ValidatedCopy();
        }

        public StillnessDetector Stillness { get; }

        /// <summary>Vrai pendant l'affichage du code.</summary>
        public bool IsShowingCode { get; private set; }

        /// <summary>Vrai quand l'écran doit dire « ne bougez pas ».</summary>
        public bool AskToHoldStill => IsShowingCode && !Stillness.IsStill;

        /// <inheritdoc />
        public ColocalizationState State => ColocalizationState.Aligned;

        public void ShowCode()
        {
            IsShowingCode = true;
            _nextSend = double.NegativeInfinity;
        }

        public void HideCode()
        {
            IsShowingCode = false;
        }

        /// <summary>À appeler une fois par image.</summary>
        /// <param name="now">Temps courant, en secondes.</param>
        /// <param name="tracking">Vrai si le suivi AR de l'hôte est complet.</param>
        /// <param name="camera">Pose de la caméra dans le repère du jeu de l'hôte.</param>
        /// <param name="cameraToScreenCenter">Décalage du modèle (<see cref="DeviceOffsetTable"/>).</param>
        /// <param name="screenCenterToCode">Centre du code vu du centre de l'écran, en mètres.</param>
        public void Tick(double now, bool tracking, Pose camera, Vector3 cameraToScreenCenter, Vector2 screenCenterToCode)
        {
            if (!IsShowingCode || !tracking || now < _nextSend)
            {
                return;
            }

            // Cadence moyenne tenue même quand les images ne tombent pas sur l'intervalle ;
            // après un trou, on repart de maintenant au lieu de rattraper.
            bool late = double.IsNegativeInfinity(_nextSend) || _nextSend + _settings.HostSendInterval < now;
            _nextSend = (late ? now : _nextSend) + _settings.HostSendInterval;
            Pose code = CodeOnScreen.CodePose(camera, cameraToScreenCenter, screenCenterToCode);
            _link.SendHostSample(new HostCodeSample(code, Stillness.IsStill, 0));
        }

        /// <inheritdoc />
        public Vector3 LocalToSquad(Vector3 localPosition) => localPosition;

        /// <inheritdoc />
        public Vector3 SquadToLocal(Vector3 squadPosition) => squadPosition;

        /// <inheritdoc />
        public Pose LocalToSquad(Pose localPose) => localPose;

        /// <inheritdoc />
        public Pose SquadToLocal(Pose squadPose) => squadPose;
    }
}
