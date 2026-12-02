using System.Collections.Generic;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Fin de groupe et dernier kill. Le serveur (#20) diffuse <c>WaveState</c> en <c>Intermission</c>
    /// pendant le pas où le dernier robot est détruit, puis envoie à la fin de ce pas la
    /// <c>ServerFrame</c> qui porte ce <c>KillConfirmed</c> : sur le fil, la fin du groupe précède son
    /// dernier kill. Pour que le consommateur traite les événements du groupe avant d'en voir la fin,
    /// le transport retient un <c>WaveState</c> en <c>Intermission</c> (et ce qui arrive après lui)
    /// jusqu'à la <c>ServerFrame</c> suivante, qu'il livre d'abord, ou au plus un pas du match
    /// (<see cref="MatchProtocol.ServerStepSeconds"/>). Les autres messages gardent l'ordre d'arrivée.
    /// </summary>
    public sealed partial class MatchTransport
    {
        private readonly List<ReceivedMatchMessage> _held = new List<ReceivedMatchMessage>();
        private double _heldUntil;

        private void Deliver(ReceivedMatchMessage received)
        {
            lock (_held)
            {
                bool endOfWave = received.Message is WaveStateMessage wave && wave.Phase == MatchPhase.Intermission;
                if (_held.Count == 0 && !endOfWave)
                {
                    _inbox.Enqueue(received);
                }
                else if (_held.Count > 0 && received.Message is ServerFrameMessage)
                {
                    _inbox.Enqueue(received); // la trame du même pas d'abord, avec le dernier kill
                    ReleaseHeld(double.PositiveInfinity, true);
                }
                else
                {
                    if (_held.Count == 0)
                    {
                        _heldUntil = _clock.ElapsedSeconds + MatchProtocol.ServerStepSeconds;
                    }

                    _held.Add(received);
                }
            }
        }

        /// <summary>Livre les messages retenus si leur délai est passé ou si <paramref name="force"/>.</summary>
        private void ReleaseHeld(double now, bool force)
        {
            lock (_held)
            {
                if (_held.Count == 0 || (!force && now < _heldUntil))
                {
                    return;
                }

                foreach (ReceivedMatchMessage held in _held)
                {
                    _inbox.Enqueue(held);
                }

                _held.Clear();
            }
        }
    }
}
