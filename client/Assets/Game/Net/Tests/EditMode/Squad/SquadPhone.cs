using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Net.Match;
using Game.Net.Tests.EndToEnd;

namespace Game.Net.Tests.Squad
{
    /// <summary>
    /// Un téléphone simulé du banc d'escouade : la pile réelle du client (<see cref="MatchTransport"/>,
    /// <see cref="ProtobufMatchSocket"/>, <c>ClientWebSocket</c>) contre le vrai serveur, plus ce que
    /// l'intégration de <c>Game.App</c> devrait tenir et qui n'existe pas encore côté produit : l'état
    /// du match vu par ce téléphone (groupe, vie des robots, statut de chaque siège, tirs de robots
    /// qui le visent). Une coupure réseau se simule par <see cref="Cut"/> : la WebSocket est
    /// interrompue sans fermeture propre et toute nouvelle connexion échoue jusqu'à <see cref="Restore"/>.
    /// Un seul thread, celui de la boucle du banc, sauf les compteurs des événements du transport.
    /// </summary>
    internal sealed class SquadPhone : IDisposable
    {
        private readonly ProtobufMatchSocket _socket;
        private WebSocket _current;
        private volatile bool _offline;
        private int _ended;
        private int _reconnections;

        public SquadPhone(int index, HttpRpcTransport rpc, IClock clock, SquadTransform localToSquad)
        {
            Index = index;
            Rpc = rpc;
            Func<CancellationToken, Task<WebSocket>> connect = ProtobufMatchSocket.Connector(new Uri(rpc.BaseUrl), _ => Task.FromResult(rpc.Token));
            _socket = new ProtobufMatchSocket(async c =>
            {
                if (_offline)
                {
                    throw new WebSocketException("coupure simulée par le banc");
                }

                WebSocket socket = new CountingWebSocket(await connect(c).ConfigureAwait(false), Bytes);
                Volatile.Write(ref _current, socket);
                return socket;
            });
            Transport = new MatchTransport(_socket, clock);
            Transport.MatchEnded += _ => Interlocked.Increment(ref _ended);
            Transport.Reconnected += () => Interlocked.Increment(ref _reconnections);
            Transport.SeatConnectionChanged += (seat, connected) => SeatChanges.Add((seat, connected));
            Frame.Set(localToSquad);
        }

        public int Index { get; }

        public HttpRpcTransport Rpc { get; }

        public MatchTransport Transport { get; }

        public CountingWebSocket.Counter Bytes { get; } = new CountingWebSocket.Counter();

        /// <summary>Colocalisation simulée : transformation connue du repère local vers celui de l'escouade.</summary>
        public FixedSquadFrame Frame { get; } = new FixedSquadFrame();

        public RemoteEntities Remote { get; } = new RemoteEntities();

        public string UserId { get; private set; } = string.Empty;

        public uint Seat => Transport.LocalSeat;

        public bool IsOffline => _offline;

        /// <summary>Le transport a rendu la place (plus de 30 s sans connexion) : retour au solo.</summary>
        public bool ReturnedToSolo => Volatile.Read(ref _ended) > 0;

        public int Reconnections => Volatile.Read(ref _reconnections);

        /// <summary>Drapeaux <c>connected</c> des sièges qui ont changé, dans l'ordre (ADR 0014).</summary>
        public List<(uint Seat, bool Connected)> SeatChanges { get; } = new List<(uint, bool)>();

        public WaveStateMessage Wave { get; private set; }

        /// <summary>Dernier <c>WaveState</c> du premier groupe en combat : sa composition après le retrait
        /// des robots que l'hôte n'a pas placés (ADR 0008, point 4).</summary>
        public WaveStateMessage FirstEncounter { get; private set; }

        /// <summary>Date (horloge du banc) de la dernière reprise de la connexion.</summary>
        public double ReconnectedAt { get; set; } = double.NegativeInfinity;

        /// <summary>Groupes terminés vus par ce téléphone (<c>WaveState</c> en <c>INTERMISSION</c>).</summary>
        public HashSet<uint> EndedWaves { get; } = new HashSet<uint>();

        public HostMigrationMessage LastMigration { get; private set; }

        public int Migrations { get; private set; }

        /// <summary>Vie de chaque robot du groupe d'après le serveur ; 0 : détruit.</summary>
        public Dictionary<uint, int> RobotHealth { get; } = new Dictionary<uint, int>();

        /// <summary>Kills reçus, avec le rang du groupe en cours à leur réception.</summary>
        public List<(uint Wave, KillConfirmedMessage Kill)> Kills { get; } = new List<(uint, KillConfirmedMessage)>();

        public Dictionary<uint, PlayerStatus> Status { get; } = new Dictionary<uint, PlayerStatus>();

        /// <summary>Tirs de robots qui visent ce téléphone, en attente du <c>DamageReport</c>.</summary>
        public Queue<RobotFireIntentMessage> IncomingFire { get; } = new Queue<RobotFireIntentMessage>();

        public Dictionary<string, int> Errors { get; } = new Dictionary<string, int>();

        public int Downs { get; private set; }

        public int Revives { get; private set; }

        public int Deaths { get; private set; }

        public PlayerStatus OwnStatus => Status.TryGetValue(Seat, out PlayerStatus s) ? s : PlayerStatus.Alive;

        public async Task JoinAsync(string matchId, bool creator)
        {
            await Transport.JoinAsync(matchId, creator, CancellationToken.None).ConfigureAwait(false);
            UserId = Transport.LocalUserId;
        }

        /// <summary>Coupe le réseau : la WebSocket est interrompue, les reconnexions échouent.</summary>
        public void Cut()
        {
            _offline = true;
            Volatile.Read(ref _current)?.Abort();
        }

        public void Restore() => _offline = false;

        /// <summary>Envoie ce qui est dû et lit tout ce qui est arrivé (ordre du README de Game.Net).</summary>
        public void Pump(double now)
        {
            Transport.Update();
            while (Transport.TryReceive(out ReceivedMatchMessage received))
            {
                Remote.Receive(received.Message, now);
                Handle(received.Message);
            }
        }

        public void Dispose() => _socket.Dispose();

        private void Handle(IMatchMessage message)
        {
            switch (message)
            {
                case WaveStateMessage wave:
                    if (wave.Wave != Wave?.Wave)
                    {
                        RobotHealth.Clear(); // nouveau groupe : mêmes identifiants de robots
                    }

                    Wave = wave;
                    FirstEncounter = wave.Wave == 1 && wave.Phase == MatchPhase.Encounter ? wave : FirstEncounter;
                    if (wave.Phase == MatchPhase.Intermission)
                    {
                        EndedWaves.Add(wave.Wave);
                    }

                    break;
                case HostMigrationMessage migration:
                    LastMigration = migration;
                    Migrations++;
                    break;
                case MatchErrorMessage error:
                    Errors[error.Code] = Errors.TryGetValue(error.Code, out int n) ? n + 1 : 1;
                    break;
                case ServerFrameMessage frame:
                    HandleEvents(frame);
                    break;
            }
        }

        private void HandleEvents(ServerFrameMessage frame)
        {
            foreach (RobotFireIntentMessage fire in frame.FireIntents)
            {
                if (fire.TargetSeat == Seat && Seat != 0)
                {
                    IncomingFire.Enqueue(fire);
                }
            }

            foreach (RobotDamagedMessage damaged in frame.RobotsDamaged)
            {
                RobotHealth[damaged.RobotId] = damaged.Health;
            }

            foreach (KillConfirmedMessage kill in frame.Kills)
            {
                RobotHealth[kill.RobotId] = 0;
                Kills.Add((Wave?.Wave ?? 0, kill));
            }

            foreach (DownedStateMessage downed in frame.Downed)
            {
                Status.TryGetValue(downed.Seat, out PlayerStatus before);
                PlayerStatus after = downed.ReviveProgress >= 1 ? PlayerStatus.Alive
                    : downed.RemainingMs > 0 ? PlayerStatus.Downed : PlayerStatus.Recovering;
                Status[downed.Seat] = after;
                if (downed.Seat == Seat && before != after)
                {
                    Downs += after == PlayerStatus.Downed ? 1 : 0;
                    Revives += after == PlayerStatus.Alive && before == PlayerStatus.Downed ? 1 : 0;
                    Deaths += after == PlayerStatus.Recovering ? 1 : 0;
                }
            }

            foreach (ScoreUpdateMessage score in frame.Scores)
            {
                if (score.Health > 0 && Status.TryGetValue(score.Seat, out PlayerStatus s) && s == PlayerStatus.Recovering)
                {
                    Status[score.Seat] = PlayerStatus.Alive; // fin de la récupération : vie pleine
                }
            }
        }
    }
}
