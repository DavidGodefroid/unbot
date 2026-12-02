using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.AR.Coloc;
using Game.Core.Contracts;
using Game.Net.Match;
using Game.Presentation;

namespace Game.App
{
    /// <summary><see cref="ISquadMatch"/> sur <see cref="MatchTransport"/> : un membre par membre.</summary>
    public sealed class MatchTransportSquadMatch : ISquadMatch, ISquadMatchEntry
    {
        public MatchTransportSquadMatch(MatchTransport transport)
        {
            Transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public event Action<string, bool> HostChanged
        {
            add => Transport.HostChanged += value;
            remove => Transport.HostChanged -= value;
        }

        public MatchTransport Transport { get; }

        public MatchConnectionState State => Transport.State;

        public string LocalUserId => Transport.LocalUserId;

        public string HostUserId => Transport.HostUserId;

        public IReadOnlyCollection<string> MemberUserIds => Transport.MemberUserIds;

        public uint LocalSeat => Transport.LocalSeat;

        public bool IsLocalHost => Transport.IsLocalHost;

        public string UserOfSeat(uint seat) => Transport.UserOfSeat(seat);

        public bool IsSeatConnected(uint seat) => Transport.IsSeatConnected(seat);

        public void Update() => Transport.Update();

        public Task JoinAsync(string matchId, CancellationToken cancellationToken) => Transport.JoinAsync(matchId, cancellationToken);

        public Task LeaveAsync(CancellationToken cancellationToken) => Transport.LeaveAsync(cancellationToken);

        public void Send(IMatchMessage message) => Transport.Send(message);

        public bool TryReceive(out ReceivedMatchMessage received) => Transport.TryReceive(out received);

        /// <summary>Écran Escouade : entre dans le match (créateur ou non) ; faux sur un refus.</summary>
        public async Task<bool> EnterAsync(string matchId, bool creator, CancellationToken cancellationToken)
        {
            try
            {
                await Transport.JoinAsync(matchId, creator, cancellationToken).ConfigureAwait(true);
                return Transport.State == MatchConnectionState.Connected;
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                return false;
            }
        }
    }

    /// <summary><see cref="ISquadRemote"/> sur <see cref="RemoteEntities"/> (150 ms de retard, section 5).</summary>
    public sealed class RemoteEntitiesSquadRemote : ISquadRemote
    {
        private readonly List<RobotView> _views = new List<RobotView>();

        public RemoteEntities Entities { get; } = new RemoteEntities();

        public void Receive(IMatchMessage message, double localSeconds) => Entities.Receive(message, localSeconds);

        public void HostChanged(double localSeconds) => Entities.Robots.HostChanged(localSeconds);

        public int SampleRobots(double localSeconds, List<SquadRobotPose> results)
        {
            _views.Clear();
            Entities.Robots.Sample(localSeconds, _views);
            for (int i = 0; i < _views.Count; i++)
            {
                RobotView view = _views[i];
                CompactRobotPoseData data = view.Data;
                results.Add(new SquadRobotPose(data.RobotId, view.Position, view.Yaw, data.State, data.TargetSeat, data.AimProgress / 255f));
            }

            return _views.Count;
        }

        /// <summary>Position interpolée, repère de l'escouade : seule la position sert, la conversion de
        /// repère se fait dans <see cref="SquadSession"/> (le <c>State</c> de <c>TeammateView</c> reste dans le
        /// repère de l'escouade après <c>SquadFrames.ToLocal</c>, défaut signalé à <c>Game.Net</c>).</summary>
        public bool TrySampleTeammate(uint seat, double localSeconds, out Vector3 position)
        {
            bool found = Entities.Teammates.TrySample(seat, localSeconds, out TeammateView view);
            position = found ? view.Position : default;
            return found;
        }
    }

    /// <summary>
    /// Ce que la colocalisation de <c>Game.AR.Coloc</c> attend du réseau, sur <see cref="ColocChannel"/> et
    /// l'horloge du match (ADR 0011 et 0012). L'« heure du serveur » de <c>Game.AR</c> est ici l'heure du
    /// match en millisecondes (<c>tick</c> / 15, <see cref="MatchClock"/>) : l'hôte date l'échantillon à la
    /// capture, le canal l'envoie en <c>match_time_s</c>, l'invité le reconvertit avec la même horloge.
    /// </summary>
    public sealed class ColocalizationLink : IColocalizationLink, IServerClock, ISquadHost
    {
        private readonly MatchTransport _transport;
        private readonly ColocChannel _channel;

        public ColocalizationLink(MatchTransport transport, IClock clock)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _channel = new ColocChannel(transport, clock ?? throw new ArgumentNullException(nameof(clock)), transport.MatchClock);
        }

        public string HostUserId => _transport.HostUserId;

        /// <summary>Chaque message reçu du transport, sur le fil de la simulation.</summary>
        public void Receive(IMatchMessage message) => _channel.Receive(message);

        public void SendHostSample(HostCodeSample sample)
        {
            if (TryServerToLocal(sample.ServerTimeMs, out double captured))
            {
                Pose code = sample.CodeInSquad;
                _channel.SendHostSample(code.Position, code.Rotation, sample.Still, sample.QrSideMetres, captured);
            }
        }

        public bool TryReceiveHostSample(out HostCodeSample sample)
        {
            sample = default;
            if (!_channel.TryTakeHostSample(out ColocSampleMessage message, out double captured))
            {
                return false;
            }

            ulong date = TryLocalToServer(captured, out ulong ms) ? ms : 0UL;
            sample = new HostCodeSample(new Pose(message.QrPosition, message.QrRotation), message.Still, date, message.QrSideM, message.FromUserId);
            return true;
        }

        public bool TryLocalToServer(double localSeconds, out ulong serverTimeMs)
        {
            double match = _transport.MatchClock.ToMatchSeconds(localSeconds);
            bool known = !double.IsNaN(match) && !double.IsInfinity(match) && match > 0;
            serverTimeMs = known ? (ulong)Math.Round(match * 1000.0) : 0UL;
            return known;
        }

        public bool TryServerToLocal(ulong serverTimeMs, out double localSeconds)
        {
            localSeconds = serverTimeMs == 0 ? double.NaN : _transport.MatchClock.ToLocalSeconds(serverTimeMs / 1000.0);
            return !double.IsNaN(localSeconds) && !double.IsInfinity(localSeconds);
        }
    }

    /// <summary>Le format des liens est celui de <see cref="QrPayload"/> (ADR 0011) : aucun autre décodeur.</summary>
    public sealed class QrPayloadLinkDecoder : ISquadLinkDecoder
    {
        public SquadLinkStatus TryDecode(string url, out SquadLink link)
        {
            QrPayloadStatus status = QrPayload.TryDecode(url, out QrPayload payload);
            link = status != QrPayloadStatus.Valid ? default
                : payload.Kind == QrPayloadKind.Resync ? new SquadLink(SquadLinkKind.Resync, payload.MatchId, null)
                : new SquadLink(SquadLinkKind.Join, payload.MatchId, payload.JoinToken);
            return status switch
            {
                QrPayloadStatus.Valid => SquadLinkStatus.Valid,
                QrPayloadStatus.UnsupportedVersion => SquadLinkStatus.UnsupportedVersion,
                QrPayloadStatus.Malformed => SquadLinkStatus.Malformed,
                _ => SquadLinkStatus.Foreign,
            };
        }
    }

    /// <summary>Étape de <see cref="ColocalizationStep"/> pour l'écran Escouade.</summary>
    public static class SquadAlignSteps
    {
        public static SquadAlignStep Of(ColocalizationStep step) => step switch
        {
            ColocalizationStep.WaitingForCode => SquadAlignStep.WaitingForCode,
            ColocalizationStep.WaitingForStillHost => SquadAlignStep.WaitingForStillHost,
            ColocalizationStep.Observing => SquadAlignStep.Observing,
            ColocalizationStep.Aligned => SquadAlignStep.Aligned,
            ColocalizationStep.TimedOut => SquadAlignStep.TimedOut,
            _ => SquadAlignStep.Idle,
        };
    }
}
