using System;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Net.Json;

namespace Game.Net
{
    /// <content>Un appel : tentatives bornées, ré-authentification, lecture du corps, file des résumés.</content>
    public sealed partial class RpcBackend
    {
        private async Task<Outcome<T>> Call<T>(string rpcId, string payload, Func<JsonValue, T> decode, bool idempotent, CancellationToken cancellationToken)
            where T : class
        {
            if (_versionMismatch)
            {
                return new Outcome<T>(BackendResult<T>.Failure(BackendErrorCode.VersionMismatch, "version majeure de l'API différente : mise à jour requise"), 0);
            }

            int allowed = 1 + (idempotent ? Math.Max(0, _options.MaxRetries) : 0);
            int attempts = 0;
            bool reauthenticated = false;
            while (true)
            {
                attempts++;
                RpcReply reply = await Bounded(token => _transport.CallAsync(rpcId, payload, token), cancellationToken).ConfigureAwait(false);
                BackendResult<T> result = Interpret(reply, decode, out bool answered);
                if (result.Error == BackendErrorCode.Unauthenticated && !reauthenticated)
                {
                    // Un 401 n'a pas exécuté le RPC : après une nouvelle session, il est refait sans compter.
                    reauthenticated = true;
                    RpcReply session = await Bounded(_transport.AuthenticateAsync, cancellationToken).ConfigureAwait(false);
                    if (session.Status == RpcStatus.Ok)
                    {
                        attempts--;
                        continue;
                    }

                    answered = false;
                    result = BackendResult<T>.Failure(session.Status == RpcStatus.Unavailable ? BackendErrorCode.Offline : BackendErrorCode.Unauthenticated, session.Detail);
                }

                if (result.Error == BackendErrorCode.Offline)
                {
                    if (attempts < allowed && await Pause(cancellationToken).ConfigureAwait(false))
                    {
                        continue;
                    }

                    // Un appel annulé par l'appelant ne dit rien de l'état du réseau.
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        SetOnline(false);
                    }
                }
                else if (result.Error == BackendErrorCode.VersionMismatch)
                {
                    RefuseOnlinePlay();
                }
                else if (result.Error == BackendErrorCode.Unauthenticated)
                {
                    // Session refusée malgré la ré-authentification : pas de jeu en ligne tant que cela dure.
                    SetOnline(false);
                }
                else if (answered)
                {
                    SetOnline(true);
                }

                return new Outcome<T>(result, attempts);
            }
        }

        /// <summary>Lit une réponse. <paramref name="answered"/> : le module a répondu (HTTP 200), donc le serveur est joignable.</summary>
        private static BackendResult<T> Interpret<T>(RpcReply reply, Func<JsonValue, T> decode, out bool answered)
            where T : class
        {
            answered = reply.Status == RpcStatus.Ok;
            switch (reply.Status)
            {
                case RpcStatus.Ok:
                    break;
                case RpcStatus.Unauthenticated:
                    return BackendResult<T>.Failure(BackendErrorCode.Unauthenticated, reply.Detail);
                case RpcStatus.Unavailable:
                    return BackendResult<T>.Failure(BackendErrorCode.Offline, reply.Detail);
                default:
                    return BackendResult<T>.Failure(BackendErrorCode.Unknown, reply.Detail);
            }

            try
            {
                JsonValue body = JsonValue.Parse(reply.Body);
                if (RpcErrors.TryRead(body, out BackendErrorCode code, out string message))
                {
                    return BackendResult<T>.Failure(code, message);
                }

                string version = body.Get("api_version").AsString();
                if (!ApiVersion.TryParseMajor(version, out _))
                {
                    return BackendResult<T>.Failure(BackendErrorCode.Unknown, "api_version mal formée : " + version);
                }

                return ApiVersion.IsCompatible(version)
                    ? BackendResult<T>.Success(decode(body))
                    : BackendResult<T>.Failure(BackendErrorCode.VersionMismatch, "version " + version + " du serveur, version " + ApiVersion.Current + " du client");
            }
            catch (JsonFormatException e)
            {
                return BackendResult<T>.Failure(BackendErrorCode.Unknown, e.Message);
            }
        }

        /// <summary>Envoie un résumé. <c>ALREADY_COMPLETED</c> après une tentative perdue : voir <see cref="SettledWithoutReward"/>.</summary>
        private async Task<BackendResult<EncounterReward>> CompleteOnce(string payload, CancellationToken cancellationToken)
        {
            Outcome<EncounterReward> outcome = await Call(RpcIds.CompleteEncounter, payload, RpcCodec.DecodeReward, true, cancellationToken).ConfigureAwait(false);
            return outcome.Attempts > 1 && outcome.Result.Error == BackendErrorCode.AlreadyCompleted
                ? BackendResult<EncounterReward>.Failure(BackendErrorCode.AlreadyCompleted, SettledWithoutReward)
                : outcome.Result;
        }

        /// <summary>
        /// Rejoue les résumés en attente, du plus ancien au plus récent. Rend l'erreur qui empêche
        /// tout appel (réseau, session, version), et le résumé reste en file ; sinon un résultat sans
        /// erreur. Une réponse hors contrat reporte le résumé (<see cref="Replay"/>) et arrête le
        /// rejeu sans bloquer l'appel qui suit.
        /// </summary>
        private async Task<BackendResult<T>> FlushPending<T>(CancellationToken cancellationToken)
            where T : class
        {
            while (_pending.TryPeekDue(_clock(), out string encounterId, out string payload))
            {
                BackendResult<EncounterReward> result = await Replay(encounterId, payload, cancellationToken).ConfigureAwait(false);
                if (Blocks(result.Error))
                {
                    return BackendResult<T>.Failure(result.Error, "résumé de rencontre en attente non envoyé : " + result.Message);
                }

                if (!Settles(result.Error))
                {
                    break;
                }
            }

            return default;
        }

        /// <summary>
        /// Rejoue un résumé de la file. Seule une réponse du contrat le règle : il est alors retiré et
        /// annoncé par <see cref="CompletionSettled"/>. Un refus hors contrat (4xx d'un
        /// intermédiaire) ou un corps illisible ne disent rien du sort de la rencontre : le résumé
        /// reste, avec un essai de plus et un délai croissant borné avant le suivant.
        /// </summary>
        private async Task<BackendResult<EncounterReward>> Replay(string encounterId, string payload, CancellationToken cancellationToken)
        {
            BackendResult<EncounterReward> result = (await Call(RpcIds.CompleteEncounter, payload, RpcCodec.DecodeReward, true, cancellationToken).ConfigureAwait(false)).Result;
            if (result.Error == BackendErrorCode.AlreadyCompleted)
            {
                result = BackendResult<EncounterReward>.Failure(BackendErrorCode.AlreadyCompleted, SettledWithoutReward);
            }

            if (Settles(result.Error))
            {
                _pending.Remove(encounterId);
                CompletionSettled?.Invoke(encounterId, result);
            }
            else if (!Blocks(result.Error))
            {
                _pending.Postpone(encounterId, _clock(), _options.ReplayBaseDelay, _options.ReplayMaxDelay);
            }

            return result;
        }

        /// <summary>Met un résumé en file. <paramref name="postpone"/> : il vient de recevoir une réponse
        /// hors contrat, son rejeu attend. Si la file déborde, le plus ancien est abandonné et annoncé.</summary>
        private void Park(string encounterId, string payload, bool postpone)
        {
            string dropped = _pending.Add(encounterId, payload);
            if (postpone)
            {
                _pending.Postpone(encounterId, _clock(), _options.ReplayBaseDelay, _options.ReplayMaxDelay);
            }

            if (dropped != null)
            {
                CompletionAbandoned?.Invoke(dropped, CompletionAbandonReason.QueueFull);
            }
        }

        /// <summary>Une tentative, bornée par le délai de garde même si le transport ignore son jeton, et
        /// qui ne lève jamais : une exception du transport vaut une indisponibilité.</summary>
        private async Task<RpcReply> Bounded(Func<CancellationToken, Task<RpcReply>> send, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return RpcReply.Failed(RpcStatus.Unavailable, "appel annulé");
            }

            using (var guard = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                try
                {
                    guard.CancelAfter(_options.CallTimeout);
                    Task<RpcReply> call = send(guard.Token);
                    Task expiry = Task.Delay(Timeout.Infinite, guard.Token);
                    if (await Task.WhenAny(call, expiry).ConfigureAwait(false) == call)
                    {
                        return await call.ConfigureAwait(false);
                    }

                    // La tâche abandonnée finira seule ; son éventuelle exception est observée ici.
                    _ = call.ContinueWith(late => late.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    return RpcReply.Failed(RpcStatus.Unavailable, cancellationToken.IsCancellationRequested ? "appel annulé" : "délai de garde dépassé");
                }
#pragma warning disable CA1031 // Toute panne du transport devient « indisponible ».
                catch (Exception e)
#pragma warning restore CA1031
                {
                    return RpcReply.Failed(RpcStatus.Unavailable, e.GetType().Name + " : " + e.Message);
                }
                finally
                {
                    guard.Cancel();
                }
            }
        }

        private async Task<bool> Pause(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(_options.RetryDelay, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        private readonly struct Outcome<T>
            where T : class
        {
            public Outcome(BackendResult<T> result, int attempts)
            {
                Result = result;
                Attempts = attempts;
            }

            public BackendResult<T> Result { get; }

            /// <summary>Tentatives qui ont pu atteindre le serveur.</summary>
            public int Attempts { get; }
        }
    }
}
