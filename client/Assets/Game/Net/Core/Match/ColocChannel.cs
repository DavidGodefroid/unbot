using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Côté réseau de la colocalisation par QR (section 5, ADR 0011 et 0012) : <c>ColocSample</c>
    /// (code 15) envoyé par l'hôte avec <c>qr_side_m</c> et <c>match_time_s</c>, l'instant de la capture
    /// dans l'horloge du match ; reçu par le nouveau joueur avec cet instant converti en heure locale
    /// par la même horloge (<see cref="MatchClock"/>, celle de <see cref="MatchTransport.MatchClock"/>).
    /// Le nouveau joueur date ses propres observations par <see cref="MatchClock.ToMatchSeconds"/> ;
    /// <c>server_time_ms</c> ne sert plus à l'appariement (ADR 0012, point 3). <c>Game.App</c> en fait
    /// l'<c>IColocalizationLink</c> du côté AR, dont <c>Game.Net</c> ne dépend pas. Un seul thread
    /// (celui de la simulation).
    /// </summary>
    public sealed class ColocChannel
    {
        private readonly IMatchTransport _transport;
        private readonly IClock _clock;
        private readonly MatchClock _matchClock;
        private double _nextSend = double.NegativeInfinity;
        private ColocSampleMessage _latest;

        public ColocChannel(IMatchTransport transport, IClock clock, MatchClock matchClock)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _matchClock = matchClock ?? throw new ArgumentNullException(nameof(matchClock));
        }

        /// <summary>
        /// Hôte : publie la pose du code dans le repère de l'escouade et son côté en mètres. Au plus
        /// <see cref="MatchProtocol.StateSendHz"/> échantillons par seconde : les autres sont jetés,
        /// pour rester sous la limite de rafale du serveur (ADR 0008, point 10). Vrai si l'échantillon part.
        /// <paramref name="captureLocalSeconds"/> : instant (horloge <c>IClock</c>) de la capture de l'image AR
        /// d'où vient la pose, pas celui de l'envoi ; converti dans l'horloge du match. Faux, sans envoi,
        /// tant que l'horloge du match n'a pas d'estimation (aucune <c>ServerFrame</c> reçue). Le serveur
        /// remplit <c>from_user_id</c> et <c>server_time_ms</c> et recopie <c>match_time_s</c>.
        /// </summary>
        public bool SendHostSample(Vector3 qrPosition, Quaternion qrRotation, bool still, float qrSideM, double captureLocalSeconds)
        {
            double now = _clock.ElapsedSeconds;
            double matchTime = _matchClock.ToMatchSeconds(captureLocalSeconds);
            if (now < _nextSend - 1e-6 || _transport.State != MatchConnectionState.Connected || double.IsNaN(matchTime))
            {
                return false;
            }

            _nextSend = now + (1.0 / MatchProtocol.StateSendHz);
            _transport.Send(new ColocSampleMessage { QrPosition = qrPosition, QrRotation = qrRotation, Still = still, QrSideM = qrSideM, MatchTimeS = matchTime });
            return true;
        }

        /// <summary>Nouveau joueur : à appeler pour chaque message reçu du transport ; les autres types, et
        /// un échantillon sans <c>match_time_s</c>, sont ignorés.</summary>
        public void Receive(IMatchMessage message)
        {
            if (message is ColocSampleMessage sample && sample.MatchTimeS > 0 && !float.IsNaN(sample.QrSideM))
            {
                _latest = sample;
            }
        }

        /// <summary>
        /// Le plus récent échantillon de l'hôte reçu depuis l'appel précédent, et l'instant local de sa
        /// capture : son <c>match_time_s</c> converti par l'horloge du match (ADR 0012, point 4 : l'appariement
        /// n'accepte qu'une image à moins de 150 ms de cet instant ; NaN sans estimation). Faux si aucun
        /// n'est arrivé.
        /// </summary>
        public bool TryTakeHostSample(out ColocSampleMessage sample, out double localSeconds)
        {
            sample = _latest;
            _latest = null;
            localSeconds = sample == null ? double.NaN : _matchClock.ToLocalSeconds(sample.MatchTimeS);
            return sample != null;
        }
    }
}
