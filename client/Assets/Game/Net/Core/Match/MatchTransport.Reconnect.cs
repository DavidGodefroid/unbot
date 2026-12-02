using System;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>Pourquoi le transport a quitté le match de lui-même.</summary>
    public enum MatchEndReason
    {
        /// <summary>Pas de reprise dans les 30 s : la place est perdue, retour au jeu solo.</summary>
        ReconnectionTimedOut = 0,
    }

    /// <summary>
    /// Reprise après une perte de connexion (section 5 : la place est gardée 30 s). Tant que
    /// <see cref="MatchProtocol.SeatHoldSeconds"/> ne sont pas écoulées, <see cref="Update"/>
    /// rouvre le socket et rejoint le même match par son identifiant : c'est la place gardée par
    /// le serveur qui autorise l'entrée, pas le jeton d'escouade, qui ne vaut que 2 minutes. Au
    /// delà, le transport revient à Disconnected et lève <see cref="MatchEnded"/> : l'application
    /// repasse en solo proprement.
    /// <list type="bullet">
    /// <item>Essais espacés de 1, 2 puis 4 s au plus ; un seul à la fois.</item>
    /// <item>Avant chaque essai : <c>shot_seq</c> repart de 1, les robots partiront complets (ADR 0008),
    /// les bases des variations reçues sont vidées et l'hôte devient inconnu (<see cref="HostChanged"/>
    /// avec un identifiant vide) : le serveur a pu en changer pendant la coupure. Le <c>SquadRoster</c>
    /// que Nakama envoie à l'entrant AVANT la réponse à <c>match_join</c> (ADR 0010, point 2) le
    /// redonne, et rien ne l'écrase ensuite.</item>
    /// <item>Un essai dont le socket se ferme avant la fin échoue ; un essai qui réussit trop
    /// tard (place perdue, match quitté) quitte aussitôt le match : pas de joueur fantôme.</item>
    /// <item>Les messages envoyés pendant la coupure sont perdus : ce sont des états que le suivant remplace,
    /// ou des tirs que le serveur n'aurait pas acceptés d'un joueur absent.</item>
    /// </list>
    /// </summary>
    public sealed partial class MatchTransport
    {
        private const double FirstRetrySeconds = 1;
        private const double MaxRetrySeconds = 4;

        private double _lostAt;
        private double _nextAttempt;
        private double _retryDelay;
        private int _attempt; // génération : un essai d'une génération passée est ignoré
        private bool _attemptRunning;

        /// <summary>La connexion est revenue dans le délai : même match, même place.</summary>
        public event Action Reconnected;

        /// <summary>Le transport a quitté le match de lui-même (Disconnected).</summary>
        public event Action<MatchEndReason> MatchEnded;

        /// <summary>Date (horloge injectée) de la perte de connexion en cours ; NaN sans coupure.</summary>
        public double DisconnectedSince => State == MatchConnectionState.Reconnecting ? _lostAt : double.NaN;

        private void ConnectionLost(double now)
        {
            lock (_gate)
            {
                _lostAt = now;
                _nextAttempt = now;
                _retryDelay = FirstRetrySeconds;
                _attempt++;
                _attemptRunning = false;
            }
        }

        private void StopReconnecting()
        {
            lock (_gate)
            {
                _attempt++;
                _attemptRunning = false;
            }
        }

        private void UpdateReconnection(double now)
        {
            int attempt;
            int closes = 0;
            string matchId;
            lock (_gate)
            {
                if (State != MatchConnectionState.Reconnecting)
                {
                    return;
                }

                if (now - _lostAt >= MatchProtocol.SeatHoldSeconds)
                {
                    attempt = -1;
                    matchId = null;
                }
                else if (_attemptRunning || now < _nextAttempt)
                {
                    return;
                }
                else
                {
                    _attemptRunning = true;
                    _nextAttempt = now + _retryDelay;
                    _retryDelay = Math.Min(MaxRetrySeconds, _retryDelay * 2);
                    attempt = _attempt;
                    matchId = _matchId;
                    closes = _closes;
                    ForgetHost();
                    _members.Clear();
                    _members.Add(LocalUserId);
                    ClearPending();
                    NewConnection(); // avant l'entrée : ce qui précède sa réponse est de la nouvelle connexion
                }
            }

            if (attempt < 0)
            {
                Reset();
                MatchEnded?.Invoke(MatchEndReason.ReconnectionTimedOut);
                return;
            }

            _ = RejoinAsync(attempt, matchId, closes);
        }

        private async Task RejoinAsync(int attempt, string matchId, int closes)
        {
            MatchSocketJoin join = null;
            try
            {
                await _socket.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                join = await _socket.JoinMatchAsync(matchId, CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // toute erreur d'un essai vaut échec : l'essai suivant est déjà prévu
            catch (Exception)
#pragma warning restore CA1031
            {
                join = null;
            }

            lock (_gate)
            {
                if (attempt != _attempt || State != MatchConnectionState.Reconnecting)
                {
                    // Quitté, ou délai dépassé, pendant l'essai : une entrée réussie quand même
                    // laisserait le socket inscrit au match (joueur fantôme, élu hôte possible).
                    if (join != null && !(State != MatchConnectionState.Disconnected && _matchId == matchId))
                    {
                        _ = LeaveLateJoinAsync(matchId);
                    }

                    return;
                }

                _attemptRunning = false;
                if (join == null || closes != _closes || !_socket.IsConnected)
                {
                    return; // échec, ou socket fermé pendant l'essai : l'essai suivant est prévu
                }

                _members.UnionWith(join.PresentUserIds);
                State = MatchConnectionState.Connected;
            }

            Reconnected?.Invoke();
        }

        private async Task LeaveLateJoinAsync(string matchId)
        {
            try
            {
                await _socket.LeaveMatchAsync(matchId, CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // socket déjà fermé : le serveur a déjà vu le départ
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }
}
