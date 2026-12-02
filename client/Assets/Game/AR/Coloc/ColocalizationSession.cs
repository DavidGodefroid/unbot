using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.Coloc
{
    /// <summary>Étape de la colocalisation, pour l'affichage.</summary>
    public enum ColocalizationStep
    {
        /// <summary>Jamais lancée : repère local seul.</summary>
        Idle = 0,
        /// <summary>Le code n'est pas suivi : viser le téléphone de l'hôte.</summary>
        WaitingForCode = 1,
        /// <summary>Code vu, mais l'hôte bouge ou ne publie rien : « ne bougez pas ».</summary>
        WaitingForStillHost = 2,
        /// <summary>Observations en cours, moyennées sur la fenêtre.</summary>
        Observing = 3,
        /// <summary>Transformation calculée.</summary>
        Aligned = 4,
        /// <summary>Délai dépassé : relancer par « resynchroniser ».</summary>
        TimedOut = 5,
    }

    /// <summary>
    /// Colocalisation du nouveau joueur (section 5, étapes 4 à 7) : machine d'états pure. À
    /// chaque image, l'adaptateur donne la pose du code suivi par AR Foundation ; la session
    /// l'apparie au dernier échantillon de l'hôte, s'il est immobile et récent, et moyenne la
    /// transformation sur <see cref="ColocalizationSettings.RequiredSamples"/> images.
    /// <para>Les deux poses sont dans le repère du jeu de chaque téléphone (y = 0 au sol
    /// détecté) : la transformation va du repère du jeu local à celui de l'hôte.</para>
    /// <para>« Resynchroniser » (<see cref="Start"/>) refait les étapes ; la transformation
    /// précédente reste en usage jusqu'à la nouvelle, et après un échec.</para>
    /// </summary>
    public sealed class ColocalizationSession : IColocalizationProvider
    {
        readonly IColocalizationLink _link;
        readonly IServerClock _clock;
        readonly ISquadHost _squadHost;
        readonly ColocalizationSettings _settings;
        readonly AlignmentEstimator _estimator;
        YawTransform _transform = YawTransform.Identity;
        bool _hasTransform;
        HostCodeSample _host;
        double _hostReceivedAt = double.NegativeInfinity;
        double _deadline;

        /// <param name="link">Réception de la pose du code de l'hôte.</param>
        /// <param name="clock">Horloge du serveur estimée par le transport.</param>
        /// <param name="squadHost">Hôte courant : seuls ses échantillons comptent.</param>
        /// <param name="settings">Réglages ; <c>null</c> pour les valeurs par défaut.</param>
        public ColocalizationSession(IColocalizationLink link, IServerClock clock, ISquadHost squadHost, ColocalizationSettings settings = null)
        {
            _link = link ?? throw new ArgumentNullException(nameof(link));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _squadHost = squadHost ?? throw new ArgumentNullException(nameof(squadHost));
            _settings = (settings ?? new ColocalizationSettings()).ValidatedCopy();
            _estimator = new AlignmentEstimator(_settings);
        }

        public ColocalizationStep Step { get; private set; }

        /// <summary>Fenêtres rejetées depuis le dernier <see cref="Start"/> (écart de plus de
        /// 3 cm ou 2° entre les images, inclinaison moyenne de plus de 1°).</summary>
        public int RejectedWindows { get; private set; }

        /// <summary>Observations de la fenêtre en cours, pour une jauge.</summary>
        public int Observations => _estimator.Count;

        /// <summary>Côté du code affiché par l'hôte, en mètres, d'après son dernier échantillon
        /// valide ; 0 tant qu'aucun n'est arrivé. Le nouveau joueur n'enregistre l'image de
        /// référence qu'une fois ce côté connu (ADR 0011, point 3).</summary>
        public float QrSideMetres { get; private set; }

        /// <summary>Échantillons reçus et jetés depuis le dernier <see cref="Start"/> : émetteur
        /// autre que l'hôte courant, pose non finie, quaternion nul, côté du code absent ou non
        /// fini, date dans le futur.</summary>
        public int InvalidSamples { get; private set; }

        /// <summary>Transformation en usage, du repère local vers celui de l'escouade.</summary>
        public YawTransform Transform => _transform;

        /// <summary>Augmente à chaque nouvelle transformation, comme <c>ISquadFrame.Version</c>.</summary>
        public int Version { get; private set; }

        /// <summary>Levé après chaque nouvelle transformation. <c>Game.App</c> y appelle
        /// <c>FixedSquadFrame.Set(new SquadTransform(Transform.Yaw, Transform.Translation))</c>.</summary>
        public event Action<ColocalizationSession> TransformChanged;

        /// <inheritdoc />
        public ColocalizationState State => Step == ColocalizationStep.Aligned ? ColocalizationState.Aligned
            : Step == ColocalizationStep.Idle || (Step == ColocalizationStep.TimedOut && !_hasTransform) ? ColocalizationState.NotAligned
            : Step == ColocalizationStep.TimedOut ? ColocalizationState.Aligned
            : ColocalizationState.Aligning;

        /// <summary>Lance ou relance la colocalisation (bouton « resynchroniser »).</summary>
        /// <param name="now">Temps courant, en secondes ; non fini, la session expire au
        /// premier <see cref="Tick"/>.</param>
        public void Start(double now)
        {
            _estimator.Clear();
            RejectedWindows = 0;
            InvalidSamples = 0;
            _host = default;
            _hostReceivedAt = double.NegativeInfinity;
            _deadline = double.IsNaN(now) || double.IsInfinity(now) ? double.NegativeInfinity : now + _settings.Timeout;
            Step = ColocalizationStep.WaitingForCode;
        }

        /// <summary>À appeler une fois par image.</summary>
        /// <param name="now">Temps courant, en secondes.</param>
        /// <param name="codeSeen">Vrai si AR Foundation suit le code (état <c>Tracking</c>) et
        /// a mis sa pose à jour à cette image.</param>
        /// <param name="codeInLocal">Pose du code dans le repère du jeu local.</param>
        public void Tick(double now, bool codeSeen, Pose codeInLocal)
        {
            bool active = Step != ColocalizationStep.Idle && Step != ColocalizationStep.Aligned && Step != ColocalizationStep.TimedOut;
            Receive(now, active);
            if (!active)
            {
                return;
            }

            if (!(now <= _deadline))
            {
                _estimator.Clear();
                Step = ColocalizationStep.TimedOut;
                return;
            }

            bool hostReady = now - _hostReceivedAt <= _settings.MaxHostSampleAge && _host.Still;
            if (!hostReady)
            {
                // L'hôte a bougé : les observations déjà faites ne valent plus.
                _estimator.Clear();
            }

            if (!codeSeen)
            {
                Step = ColocalizationStep.WaitingForCode;
                return;
            }

            if (!hostReady)
            {
                Step = ColocalizationStep.WaitingForStillHost;
                return;
            }

            Step = ColocalizationStep.Observing;
            _estimator.Add(_host.CodeInSquad, codeInLocal);
            if (!_estimator.IsFull)
            {
                return;
            }

            if (_estimator.TryCompute(out YawTransform found))
            {
                _transform = found;
                _hasTransform = true;
                Step = ColocalizationStep.Aligned;
                Version++;
                TransformChanged?.Invoke(this);
            }
            else
            {
                RejectedWindows++;
            }

            _estimator.Clear();
        }

        void Receive(double now, bool active)
        {
            string host = _squadHost.HostUserId;
            while (_link.TryReceiveHostSample(out HostCodeSample sample))
            {
                if (!active)
                {
                    continue;
                }

                float side = sample.QrSideMetres;
                bool future = _clock.TryServerToLocal(sample.ServerTimeMs, out double date) && date > now + _settings.PairingTolerance;
                if (string.IsNullOrEmpty(host) || sample.FromUserId != host || !AlignmentEstimator.IsUsable(sample.CodeInSquad)
                    || !(side > 0f) || float.IsInfinity(side) || future)
                {
                    InvalidSamples++;
                    continue;
                }

                QrSideMetres = side;
                _host = sample;
                _hostReceivedAt = now;
            }
        }

        /// <inheritdoc />
        public Vector3 LocalToSquad(Vector3 localPosition) => _transform.Apply(localPosition);

        /// <inheritdoc />
        public Vector3 SquadToLocal(Vector3 squadPosition) => _transform.ApplyInverse(squadPosition);

        /// <inheritdoc />
        public Pose LocalToSquad(Pose localPose) => _transform.Apply(localPose);

        /// <inheritdoc />
        public Pose SquadToLocal(Pose squadPose) => _transform.ApplyInverse(squadPose);
    }
}
