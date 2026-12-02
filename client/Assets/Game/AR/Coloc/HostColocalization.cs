using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.Coloc
{
    /// <summary>
    /// Côté hôte de la colocalisation (section 5, étapes 2, 3 et 5). Son repère est celui de
    /// l'escouade : comme <see cref="IColocalizationProvider"/>, c'est l'identité. Pendant
    /// l'affichage du code, il publie la pose du code une fois par
    /// <see cref="ColocalizationSettings.HostSendInterval"/> en moyenne, avec le côté du code,
    /// la date de l'image à l'horloge du serveur et l'immobilité : accéléromètre ET pose AR
    /// (ADR 0011, points 3 et 4).
    /// </summary>
    public sealed class HostColocalization : IColocalizationProvider
    {
        readonly IColocalizationLink _link;
        readonly IServerClock _clock;
        readonly ColocalizationSettings _settings;
        double _nextSend = double.NegativeInfinity;

        /// <param name="link">Envoi de la pose du code.</param>
        /// <param name="clock">Horloge du serveur estimée par le transport.</param>
        /// <param name="stillness">Détecteur nourri par l'accéléromètre ; <c>null</c> pour un
        /// détecteur aux valeurs par défaut.</param>
        /// <param name="settings">Réglages ; <c>null</c> pour les valeurs par défaut.</param>
        public HostColocalization(IColocalizationLink link, IServerClock clock, StillnessDetector stillness = null, ColocalizationSettings settings = null)
        {
            _link = link ?? throw new ArgumentNullException(nameof(link));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            Stillness = stillness ?? new StillnessDetector();
            _settings = (settings ?? new ColocalizationSettings()).ValidatedCopy();
        }

        /// <summary>Immobilité d'après l'accéléromètre, nourrie par l'adaptateur.</summary>
        public StillnessDetector Stillness { get; }

        /// <summary>Immobilité d'après la pose AR de la caméra, nourrie par <see cref="Tick"/>.</summary>
        public PoseStillnessDetector PoseStillness { get; } = new PoseStillnessDetector();

        /// <summary>Vrai si les deux détecteurs disent l'hôte immobile.</summary>
        public bool IsStill => Stillness.IsStill && PoseStillness.IsStill;

        /// <summary>Vrai pendant l'affichage du code.</summary>
        public bool IsShowingCode { get; private set; }

        /// <summary>Côté du code affiché, en mètres ; 0 s'il n'est pas affiché.</summary>
        public float QrSideMetres { get; private set; }

        /// <summary>Vrai quand l'écran doit dire « ne bougez pas ».</summary>
        public bool AskToHoldStill => IsShowingCode && !IsStill;

        /// <inheritdoc />
        public ColocalizationState State => ColocalizationState.Aligned;

        /// <summary>Affiche le code : à appeler après que l'affichage a donné sa taille.</summary>
        /// <param name="qrSideMetres">Côté du code affiché, zone blanche comprise, en mètres
        /// (<c>HostQrDisplay.WidthMetres</c>).</param>
        /// <exception cref="ArgumentOutOfRangeException">Côté nul, négatif ou non fini.</exception>
        public void ShowCode(float qrSideMetres)
        {
            if (!(qrSideMetres > 0f) || float.IsInfinity(qrSideMetres))
            {
                throw new ArgumentOutOfRangeException(nameof(qrSideMetres), "Côté du code hors domaine.");
            }

            QrSideMetres = qrSideMetres;
            IsShowingCode = true;
            _nextSend = double.NegativeInfinity;
        }

        public void HideCode()
        {
            IsShowingCode = false;
            QrSideMetres = 0f;
        }

        /// <summary>À appeler une fois par image.</summary>
        /// <param name="now">Date de l'image AR, en secondes, à l'horloge locale de <see cref="IServerClock"/>.</param>
        /// <param name="tracking">Vrai si le suivi AR de l'hôte est complet.</param>
        /// <param name="camera">Pose de la caméra dans le repère du jeu de l'hôte.</param>
        /// <param name="cameraToScreenCenter">Décalage du modèle (<see cref="DeviceOffsetTable"/>).</param>
        /// <param name="screenCenterToCode">Centre du code vu du centre de l'écran, en mètres.</param>
        public void Tick(double now, bool tracking, Pose camera, Vector3 cameraToScreenCenter, Vector2 screenCenterToCode)
        {
            if (tracking)
            {
                PoseStillness.Add(now, camera);
            }
            else
            {
                PoseStillness.Reset();
            }

            if (!IsShowingCode || !tracking || now < _nextSend)
            {
                return;
            }

            // Cadence moyenne tenue même quand les images ne tombent pas sur l'intervalle ;
            // après un trou, on repart de maintenant au lieu de rattraper.
            bool late = double.IsNegativeInfinity(_nextSend) || _nextSend + _settings.HostSendInterval < now;
            _nextSend = (late ? now : _nextSend) + _settings.HostSendInterval;
            Pose code = CodeOnScreen.CodePose(camera, cameraToScreenCenter, screenCenterToCode);
            ulong serverTime = _clock.TryLocalToServer(now, out ulong ms) ? ms : 0UL;
            _link.SendHostSample(new HostCodeSample(code, IsStill, serverTime, QrSideMetres));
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
