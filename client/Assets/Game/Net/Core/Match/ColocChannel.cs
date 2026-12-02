using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Heure du serveur vue du client, estimée à partir des seuls messages qu'il date lui-même :
    /// <c>ColocSample.server_time_ms</c> (le serveur de match la remplit à la réception de l'hôte).
    /// Chaque réception donne <c>local − serveur = décalage + latence de descente</c> ; le minimum
    /// d'une fenêtre glissante de <see cref="WindowSeconds"/> filtre la gigue, comme <see cref="RemoteClock"/>.
    /// La latence minimale de descente n'est pas observable d'un seul côté : une date convertie est
    /// donc l'instant local où un message daté alors serait arrivé au plus vite, en retard de cette
    /// latence minimale sur l'instant réel. Un seul thread.
    /// </summary>
    public sealed class ServerTimeEstimate
    {
        public const double WindowSeconds = 4;

        private readonly Queue<(double Local, double Offset)> _window = new Queue<(double, double)>();

        public bool HasEstimate => _window.Count > 0;

        /// <summary>Plus petit <c>local − serveur</c> de la fenêtre, en secondes.</summary>
        public double OffsetSeconds { get; private set; }

        public void AddSample(ulong serverTimeMs, double localSeconds)
        {
            double offset = localSeconds - (serverTimeMs / 1000.0);
            while (_window.Count > 0 && _window.Peek().Local < localSeconds - WindowSeconds)
            {
                _window.Dequeue();
            }

            _window.Enqueue((localSeconds, offset));
            double min = double.PositiveInfinity;
            foreach ((double _, double o) in _window)
            {
                min = Math.Min(min, o);
            }

            OffsetSeconds = min;
        }

        /// <summary>Date locale (secondes de <see cref="IClock"/>) d'une heure du serveur ; NaN sans estimation.</summary>
        public double ToLocalSeconds(ulong serverTimeMs) => HasEstimate ? (serverTimeMs / 1000.0) + OffsetSeconds : double.NaN;
    }

    /// <summary>
    /// Côté réseau de la colocalisation par QR (section 5, ADR 0011) : <c>ColocSample</c> (code 15)
    /// envoyé par l'hôte avec <c>qr_side_m</c>, reçu par le nouveau joueur avec sa date convertie en
    /// heure locale. <c>Game.App</c> en fait l'<c>IColocalizationLink</c> du côté AR, dont <c>Game.Net</c>
    /// ne dépend pas. Un seul thread (celui de la simulation).
    /// </summary>
    public sealed class ColocChannel
    {
        private readonly IMatchTransport _transport;
        private readonly IClock _clock;
        private double _nextSend = double.NegativeInfinity;
        private ColocSampleMessage _latest;

        public ColocChannel(IMatchTransport transport, IClock clock)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        public ServerTimeEstimate ServerTime { get; } = new ServerTimeEstimate();

        /// <summary>
        /// Hôte : publie la pose du code dans le repère de l'escouade et son côté en mètres. Au plus
        /// <see cref="MatchProtocol.StateSendHz"/> échantillons par seconde : les autres sont jetés,
        /// pour rester sous la limite de rafale du serveur (ADR 0008, point 10). Vrai si l'échantillon part.
        /// Le serveur remplit <c>from_user_id</c> et <c>server_time_ms</c>.
        /// </summary>
        public bool SendHostSample(Vector3 qrPosition, Quaternion qrRotation, bool still, float qrSideM)
        {
            double now = _clock.ElapsedSeconds;
            if (now < _nextSend - 1e-6 || _transport.State != MatchConnectionState.Connected)
            {
                return false;
            }

            _nextSend = now + (1.0 / MatchProtocol.StateSendHz);
            _transport.Send(new ColocSampleMessage { QrPosition = qrPosition, QrRotation = qrRotation, Still = still, QrSideM = qrSideM });
            return true;
        }

        /// <summary>Nouveau joueur : à appeler pour chaque message reçu du transport ; les autres types sont ignorés.</summary>
        public void Receive(IMatchMessage message, double localSeconds)
        {
            if (message is ColocSampleMessage sample && sample.ServerTimeMs > 0 && !float.IsNaN(sample.QrSideM))
            {
                ServerTime.AddSample(sample.ServerTimeMs, localSeconds);
                _latest = sample;
            }
        }

        /// <summary>
        /// Le plus récent échantillon de l'hôte reçu depuis l'appel précédent, et la date locale de son
        /// <c>server_time_ms</c> converti par <see cref="ServerTime"/> (ADR 0011, point 4 : l'appariement
        /// n'accepte qu'une image à moins de 150 ms de cette date). Faux si aucun n'est arrivé.
        /// </summary>
        public bool TryTakeHostSample(out ColocSampleMessage sample, out double localSeconds)
        {
            sample = _latest;
            _latest = null;
            localSeconds = sample == null ? double.NaN : ServerTime.ToLocalSeconds(sample.ServerTimeMs);
            return sample != null;
        }
    }
}
