using System;
using System.Collections.Generic;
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
    /// chaque image, l'adaptateur donne la pose du code suivi par AR Foundation et la date de
    /// l'image ; la session garde ces images <see cref="ColocalizationSettings.ObservationMemory"/>
    /// secondes. Chaque échantillon de l'hôte, daté à l'horloge du serveur et converti par
    /// <see cref="IServerClock"/>, est apparié UNE fois à l'image la plus proche en date, à
    /// <see cref="ColocalizationSettings.PairingTolerance"/> près (ADR 0011, point 4), s'il dit
    /// l'hôte immobile ; sinon la fenêtre est vidée. La transformation est la moyenne de
    /// <see cref="ColocalizationSettings.RequiredSamples"/> paires.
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
        readonly List<(double Time, Pose Pose)> _observations = new List<(double, Pose)>();
        readonly List<(double Time, HostCodeSample Sample)> _pending = new List<(double, HostCodeSample)>();
        YawTransform _transform = YawTransform.Identity;
        bool _hasTransform;
        bool _hostStill;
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

        /// <summary>Paires de la fenêtre en cours, pour une jauge.</summary>
        public int Observations => _estimator.Count;

        /// <summary>Côté du code affiché par l'hôte, en mètres, d'après son dernier échantillon
        /// valide ; 0 tant qu'aucun n'est arrivé. Le nouveau joueur n'enregistre l'image de
        /// référence qu'une fois ce côté connu (ADR 0011, point 3).</summary>
        public float QrSideMetres { get; private set; }

        /// <summary>Échantillons reçus et jetés : émetteur autre que l'hôte courant, pose non
        /// finie, quaternion nul, côté du code absent, date dans le futur.</summary>
        public int InvalidSamples { get; private set; }

        /// <summary>Échantillons immobiles sans image du nouveau joueur à moins de
        /// <see cref="ColocalizationSettings.PairingTolerance"/> : non datés, trop vieux, code
        /// non vu à ce moment.</summary>
        public int UnpairedSamples { get; private set; }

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
            _observations.Clear();
            _pending.Clear();
            RejectedWindows = 0;
            InvalidSamples = 0;
            UnpairedSamples = 0;
            _hostStill = false;
            _hostReceivedAt = double.NegativeInfinity;
            _deadline = double.IsNaN(now) || double.IsInfinity(now) ? double.NegativeInfinity : now + _settings.Timeout;
            Step = ColocalizationStep.WaitingForCode;
        }

        /// <summary>À appeler une fois par image, l'image datée de <paramref name="now"/>.</summary>
        public void Tick(double now, bool codeSeen, Pose codeInLocal) => Tick(now, codeSeen, codeInLocal, now);

        /// <summary>À appeler une fois par image.</summary>
        /// <param name="now">Temps courant, en secondes, à l'horloge locale de <see cref="IServerClock"/>.</param>
        /// <param name="codeSeen">Vrai si AR Foundation suit le code (état <c>Tracking</c>) et
        /// a mis sa pose à jour à cette image.</param>
        /// <param name="codeInLocal">Pose du code dans le repère du jeu local.</param>
        /// <param name="observedAt">Date de l'image AR qui a donné cette pose, même horloge.</param>
        public void Tick(double now, bool codeSeen, Pose codeInLocal, double observedAt)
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

            if (codeSeen && AlignmentEstimator.IsUsable(codeInLocal) && observedAt > now - _settings.ObservationMemory && observedAt <= now)
            {
                _observations.Add((observedAt, codeInLocal));
            }

            _observations.RemoveAll(o => o.Time <= now - _settings.ObservationMemory);
            PairReadySamples(now);
            bool hostReady = _hostStill && now - _hostReceivedAt <= _settings.MaxHostSampleAge;
            if (!hostReady)
            {
                // L'hôte bouge ou se tait : les paires déjà faites ne valent plus.
                _estimator.Clear();
            }

            if (Step != ColocalizationStep.Aligned)
            {
                Step = !codeSeen ? ColocalizationStep.WaitingForCode
                    : !hostReady ? ColocalizationStep.WaitingForStillHost
                    : ColocalizationStep.Observing;
            }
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
                double date = 0.0;
                bool dated = sample.ServerTimeMs != 0 && _clock.TryServerToLocal(sample.ServerTimeMs, out date);
                if (string.IsNullOrEmpty(host) || sample.FromUserId != host || !AlignmentEstimator.IsUsable(sample.CodeInSquad)
                    || !(side > 0f) || float.IsInfinity(side) || (dated && date > now + _settings.PairingTolerance))
                {
                    InvalidSamples++;
                    continue;
                }

                QrSideMetres = side;
                _hostReceivedAt = now;
                if (!dated)
                {
                    // Sans date, aucun appariement possible ; un hôte qui bouge compte quand même.
                    UnpairedSamples++;
                    _hostStill &= sample.Still;
                    continue;
                }

                int at = _pending.Count;
                while (at > 0 && _pending[at - 1].Time > date)
                {
                    at--;
                }

                _pending.Insert(at, (date, sample));
            }
        }

        void PairReadySamples(double now)
        {
            // Un échantillon attend que toutes les images à moins de PairingTolerance soient là.
            while (_pending.Count > 0 && _pending[0].Time + _settings.PairingTolerance <= now && Step != ColocalizationStep.Aligned)
            {
                (double date, HostCodeSample sample) = _pending[0];
                _pending.RemoveAt(0);
                _hostStill = sample.Still;
                if (!sample.Still)
                {
                    _estimator.Clear();
                    continue;
                }

                int best = -1;
                for (int i = 0; i < _observations.Count; i++)
                {
                    double gap = Math.Abs(_observations[i].Time - date);
                    if (gap <= _settings.PairingTolerance && (best < 0 || gap < Math.Abs(_observations[best].Time - date)))
                    {
                        best = i;
                    }
                }

                if (best < 0)
                {
                    UnpairedSamples++;
                    continue;
                }

                // Chaque image et chaque échantillon ne servent qu'une fois.
                _estimator.Add(sample.CodeInSquad, _observations[best].Pose);
                _observations.RemoveRange(0, best + 1);
                if (_estimator.IsFull)
                {
                    Conclude();
                }
            }
        }

        void Conclude()
        {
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
