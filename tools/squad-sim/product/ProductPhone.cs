using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;
using Game.Net.Tests.EndToEnd;
using Game.Net.Tests.Squad;

namespace Game.App.SquadBench
{
    /// <summary>
    /// Un téléphone du banc sur le code du produit : la pile réseau réelle (<see cref="ProtobufMatchSocket"/>,
    /// <see cref="MatchTransport"/>), les adaptateurs de <c>Game.App</c> (<see cref="MatchTransportSquadMatch"/>,
    /// <see cref="RemoteEntitiesSquadRemote"/>) et la <see cref="SquadSession"/> du produit, joueur et hôte.
    /// Seuls sont simulés la colocalisation (<see cref="FixedSquadFrame"/> posée d'avance), la géométrie
    /// locale (<see cref="LocalGeometry"/>, la cour commune vue du repère local) et, par
    /// <see cref="ProductPilot"/>, la caméra et les entrées. Une coupure réseau se simule par
    /// <see cref="Cut"/> : WebSocket interrompue, reconnexions refusées jusqu'à <see cref="Restore"/>.
    /// </summary>
    internal sealed class ProductPhone : IDisposable
    {
        private readonly ProtobufMatchSocket _socket;
        private readonly Recorder _recorder;
        private WebSocket _current;
        private volatile bool _offline;
        private int _reconnections;

        public ProductPhone(int index, HttpRpcTransport rpc, IClock clock, BalanceConfig config, FakeWorldGeometry yard, ulong seed)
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
            Transport.Reconnected += () => Interlocked.Increment(ref _reconnections);
            Transport.SeatConnectionChanged += (seat, connected) => SeatChanges.Add((seat, connected));
            ToSquad = SquadArena.LocalToSquad[index];
            var frame = new FixedSquadFrame();
            frame.Set(ToSquad);
            Frame = new SquadFrameColocalization(frame);
            Geometry = new LocalGeometry(yard, ToSquad);
            _recorder = new Recorder(this);
            Seed = seed;
            Config = config;
        }

        public int Index { get; }

        public HttpRpcTransport Rpc { get; }

        public MatchTransport Transport { get; }

        public CountingWebSocket.Counter Bytes { get; } = new CountingWebSocket.Counter();

        public SquadTransform ToSquad { get; }

        public SquadFrameColocalization Frame { get; }

        public LocalGeometry Geometry { get; }

        public BalanceConfig Config { get; }

        public ulong Seed { get; }

        /// <summary>La session du produit, créée à l'entrée dans le match.</summary>
        public SquadSession Session { get; private set; }

        public string UserId => Transport.LocalUserId;

        public uint Seat => Transport.LocalSeat;

        public bool IsOffline => _offline;

        public int Reconnections => Volatile.Read(ref _reconnections);

        /// <summary>Le transport a rendu la place (plus de 30 s sans connexion) : retour au solo.</summary>
        public bool ReturnedToSolo => Transport.State == MatchConnectionState.Disconnected;

        public double ReconnectedAt { get; set; } = double.NegativeInfinity;

        public List<(uint Seat, bool Connected)> SeatChanges { get; } = new List<(uint, bool)>();

        /// <summary>Ce que ce téléphone a reçu, vu au passage par l'interpolation.</summary>
        public Recorder Seen => _recorder;

        public async Task JoinAsync(string matchId, bool creator)
        {
            await Transport.JoinAsync(matchId, creator, CancellationToken.None).ConfigureAwait(false);
            // Comme SquadRuntime : adaptateurs et session une fois entré ; HostChanged de l'entrée est levé
            // par le premier Update, donc après l'abonnement de la session.
            Session = new SquadSession(Config, new MatchTransportSquadMatch(Transport), _recorder, Frame, Geometry, 1, Seed);
        }

        public void Cut()
        {
            _offline = true;
            Volatile.Read(ref _current)?.Abort();
        }

        public void Restore() => _offline = false;

        public void Dispose()
        {
            Session?.Detach();
            _socket.Dispose();
        }

        /// <summary>
        /// <see cref="ISquadRemote"/> du produit (<see cref="RemoteEntitiesSquadRemote"/>) qui note au passage
        /// ce que le banc mesure : chaque message reçu y passe avant l'état du match de la session.
        /// </summary>
        internal sealed class Recorder : ISquadRemote
        {
            private readonly ProductPhone _phone;
            private readonly RemoteEntitiesSquadRemote _inner = new RemoteEntitiesSquadRemote();
            private PlayerStatus _status = PlayerStatus.Alive;

            public Recorder(ProductPhone phone) => _phone = phone;

            public RemoteEntities Entities => _inner.Entities;

            public Dictionary<string, int> Errors { get; } = new Dictionary<string, int>();

            /// <summary>Kills reçus, avec le rang du groupe en cours à leur réception.</summary>
            public List<(uint Wave, KillConfirmedMessage Kill)> Kills { get; } = new List<(uint, KillConfirmedMessage)>();

            public List<PickupGrantedMessage> Grants { get; } = new List<PickupGrantedMessage>();

            /// <summary>Robots composés par le serveur pour le premier groupe (le plus grand <c>WaveState</c> en combat).</summary>
            public int Composed { get; private set; }

            /// <summary>Dernier <c>WaveState</c> du premier groupe en combat : la composition après retrait des non placés.</summary>
            public WaveStateMessage FirstEncounter { get; private set; }

            public HashSet<uint> EndedWaves { get; } = new HashSet<uint>();

            public int Migrations { get; private set; }

            /// <summary>Mises à terre du joueur : passages de <c>SquadSession.OwnStatus</c> du produit à <c>DOWNED</c>.</summary>
            public int Downs { get; private set; }

            /// <summary>Relèves du joueur : passages de <c>OwnStatus</c> de <c>DOWNED</c> à <c>ALIVE</c>.</summary>
            public int Revives { get; private set; }

            /// <summary>Mises à terre de tous les sièges, vues dans les <c>DownedState</c> reçus.</summary>
            public int SeatDowns { get; private set; }

            /// <summary><c>MatchError</c> reçus, par « code : détail » (le détail désigne le chemin du serveur).</summary>
            public Dictionary<string, int> ErrorPaths { get; } = new Dictionary<string, int>();

            /// <summary>Suit le statut du joueur tel que le produit le tient, après chaque pas de la session.</summary>
            public void TrackOwn(PlayerStatus status)
            {
                Downs += status == PlayerStatus.Downed && _status != PlayerStatus.Downed ? 1 : 0;
                Revives += status == PlayerStatus.Alive && _status == PlayerStatus.Downed ? 1 : 0;
                _status = status;
            }

            /// <summary>
            /// Sièges membres du match à la fin de chaque groupe, vus avant son <c>WaveState</c> d'entracte :
            /// ceux du dernier <c>SquadRoster</c>, plus ceux qui en sont sortis à terre (place libérée, mise à
            /// terre en cours : ADR 0008, point 7), que le serveur garde dans ses places jusqu'à leur issue.
            /// </summary>
            public Dictionary<uint, HashSet<uint>> MembersAtEnd { get; } = new Dictionary<uint, HashSet<uint>>();

            /// <summary>Morts sans relève (<c>DownedState</c> à 0 ms, non relevé), par groupe réglé et siège.</summary>
            public HashSet<(uint Wave, uint Seat)> Deaths { get; } = new HashSet<(uint, uint)>();

            /// <summary>Objets accordés, par groupe réglé, siège et objet (prêt d'arme si c'est une caisse d'armes).</summary>
            public List<(uint Wave, uint Seat, uint PickupId)> GrantsByWave { get; } = new List<(uint, uint, uint)>();

            private readonly HashSet<uint> _roster = new HashSet<uint>();
            private readonly Dictionary<uint, bool> _downed = new Dictionary<uint, bool>();
            private uint _wave;

            /// <summary>Groupe auquel le serveur rattache un événement reçu maintenant : celui en cours, ou le suivant pendant l'entracte.</summary>
            private uint SettledWave => EndedWaves.Contains(_wave) ? _wave + 1 : _wave;

            public void Receive(IMatchMessage message, double localSeconds)
            {
                Note(message);
                _inner.Receive(message, localSeconds);
            }

            public void HostChanged(double localSeconds) => _inner.HostChanged(localSeconds);

            public int SampleRobots(double localSeconds, List<SquadRobotPose> results) => _inner.SampleRobots(localSeconds, results);

            public bool TrySampleTeammate(uint seat, double localSeconds, out Vector3 position) => _inner.TrySampleTeammate(seat, localSeconds, out position);

            private void Note(IMatchMessage message)
            {
                switch (message)
                {
                    case MatchErrorMessage error:
                        Errors[error.Code] = Errors.TryGetValue(error.Code, out int n) ? n + 1 : 1;
                        string path = error.Code + " : " + error.Detail;
                        ErrorPaths[path] = ErrorPaths.TryGetValue(path, out int p) ? p + 1 : 1;
                        break;
                    case WaveStateMessage wave:
                        if (wave.Wave == 1 && wave.Phase == MatchPhase.Encounter)
                        {
                            FirstEncounter = wave;
                            Composed = Math.Max(Composed, wave.Spawns.Count);
                        }

                        if (wave.Phase == MatchPhase.Encounter)
                        {
                            _wave = wave.Wave;
                        }

                        if (wave.Phase == MatchPhase.Intermission && EndedWaves.Add(wave.Wave))
                        {
                            var members = new HashSet<uint>(_roster);
                            foreach (KeyValuePair<uint, bool> seat in _downed)
                            {
                                if (seat.Value)
                                {
                                    members.Add(seat.Key);
                                }
                            }

                            MembersAtEnd[wave.Wave] = members;
                        }

                        break;
                    case SquadRosterMessage roster:
                        _roster.Clear();
                        foreach (SeatAssignmentData seat in roster.Seats)
                        {
                            _roster.Add(seat.Seat);
                        }

                        break;
                    case HostMigrationMessage _:
                        Migrations++;
                        break;
                    case PickupGrantedMessage granted:
                        Grants.Add(granted);
                        GrantsByWave.Add((SettledWave, granted.Seat, granted.PickupId));
                        break;
                    case ServerFrameMessage frame:
                        foreach (KillConfirmedMessage kill in frame.Kills)
                        {
                            Kills.Add((_phone.Session?.State.Wave?.Wave ?? 0, kill));
                        }

                        foreach (DownedStateMessage downed in frame.Downed)
                        {
                            bool resolved = downed.ReviveProgress >= 1 || downed.RemainingMs == 0;
                            bool wasDowned = _downed.TryGetValue(downed.Seat, out bool d) && d;
                            _downed[downed.Seat] = !resolved;
                            if (downed.ReviveProgress < 1 && downed.RemainingMs == 0)
                            {
                                Deaths.Add((SettledWave, downed.Seat)); // le serveur annonce la mort par un DownedState vide
                            }

                            SeatDowns += !resolved && !wasDowned ? 1 : 0;
                        }

                        break;
                }
            }
        }
    }
}
