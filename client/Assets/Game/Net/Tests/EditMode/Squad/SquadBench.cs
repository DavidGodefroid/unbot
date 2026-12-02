using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Testing;
using Game.Net.Json;
using Game.Net.Match;
using Game.Net.Tests.EndToEnd;
using NUnit.Framework;

namespace Game.Net.Tests.Squad
{
    /// <summary>
    /// Le banc : quatre téléphones dans une escouade du VRAI serveur, joués en temps réel à 30 pas par
    /// seconde sur le thread du test. À chaque pas et pour chaque téléphone, dans l'ordre du README de
    /// Game.Net : réception, joueur simulé, simulation des robots si c'est l'hôte. L'hôte change sur
    /// <see cref="MatchTransport.HostChanged"/> : le nouvel hôte reprend depuis le dernier
    /// <c>HostMigration</c> reçu. Mesures : écart entre les robots affichés par chaque non-hôte et ceux
    /// de l'hôte 150 ms plus tôt, octets de charge utile WebSocket de chaque téléphone.
    /// </summary>
    internal sealed class SquadBench : IDisposable
    {
        public const int Players = 4;
        private const double StepSeconds = 1.0 / 30;
        private const double SettleAfterMigrationSeconds = 2;

        private readonly StopwatchClock _clock = new StopwatchClock();
        private readonly bool[] _becameHost = new bool[Players];
        private readonly List<(double Time, uint Tick, Dictionary<uint, Vector3> Robots)> _history = new List<(double, uint, Dictionary<uint, Vector3>)>();
        private int _historyHost = -1;
        private double _lastMigration = double.NegativeInfinity;
        private long _steps;

        private SquadBench()
        {
            Config = RealServerTests.Balance;
            World = SquadArena.Build();
        }

        public BalanceConfig Config { get; }

        public FakeWorldGeometry World { get; }

        public List<SquadPhone> Phones { get; } = new List<SquadPhone>();

        public List<SquadBot> Bots { get; } = new List<SquadBot>();

        public SquadHost[] Hosts { get; } = new SquadHost[Players];

        public string MatchId { get; private set; }

        public double Now => _clock.ElapsedSeconds;

        /// <summary>Écarts mesurés, en centimètres, entre robot affiché par un non-hôte et robot de l'hôte 150 ms plus tôt.</summary>
        public List<double> ErrorsCm { get; } = new List<double>();

        /// <summary>Écarts mesurés, en centimètres, au pas de l'hôte que l'interpolateur dit rendre.</summary>
        public List<double> ReconstructionCm { get; } = new List<double>();

        public List<SquadHost> FormerHosts { get; } = new List<SquadHost>();

        /// <summary>Crée quatre comptes, l'escouade (le premier en est le créateur et l'hôte) et y fait
        /// entrer les quatre téléphones par la pile réelle, puis attend que chacun connaisse son siège et
        /// le premier groupe.</summary>
        public static SquadBench Open()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("UNBOT_SQUAD_PG")))
            {
                Assert.Ignore("UNBOT_SQUAD_PG absent : banc d'escouade lancé seulement par tools/squad-sim/run.sh.");
            }

            var bench = new SquadBench();
            string token = null;
            for (int i = 0; i < Players; i++)
            {
                HttpRpcTransport rpc = RealServerTests.Connect();
                Assert.AreEqual(RpcStatus.Ok, rpc.AuthenticateAsync(CancellationToken.None).Result.Status);
                var phone = new SquadPhone(i, rpc, bench._clock, SquadArena.LocalToSquad[i]);
                bench.Phones.Add(phone);
                if (i == 0)
                {
                    JsonValue squad = JsonValue.Parse(Call(rpc, "rpc_create_squad", "{\"cell\":\"" + RealServerTests.Cell + "\"}"));
                    bench.MatchId = squad.Get("match_id").AsString();
                    token = squad.Get("join_token").AsString();
                }
                else
                {
                    Call(rpc, "rpc_join_squad", "{\"join_token\":\"" + token + "\"}");
                    token = JsonValue.Parse(Call(bench.Phones[0].Rpc, "rpc_create_squad", "{}")).Get("join_token").AsString(); // usage unique (ADR 0011)
                }

                Assert.IsTrue(phone.JoinAsync(bench.MatchId, i == 0).Wait(15000), "entrée dans le match en 15 s");
                int index = i;
                phone.Transport.HostChanged += (_, local) => bench.OnHostChanged(index, local);
                phone.Transport.Reconnected += () => phone.ReconnectedAt = bench.Now;
                bench.Bots.Add(new SquadBot(phone, bench.Config, bench.World, SquadArena.Homes[i], 1000UL + (ulong)i));
            }

            bench.RunUntil(() => bench.Phones.All(p => p.Seat != 0 && p.Wave?.Wave == 1), 15, "sièges et premier groupe connus de chacun");
            return bench;
        }

        /// <summary>Joue jusqu'à ce que <paramref name="done"/> soit vrai ; échoue au-delà de <paramref name="timeoutSeconds"/>.</summary>
        public void RunUntil(Func<bool> done, double timeoutSeconds, string what, Action perStep = null)
        {
            double end = Now + timeoutSeconds;
            while (!done())
            {
                if (Now > end)
                {
                    Assert.Fail("pas atteint en " + timeoutSeconds + " s : " + what + "\n" + Describe());
                }

                Step();
                perStep?.Invoke();
                Thread.Sleep(Math.Max(0, (int)(((_steps * StepSeconds) - Now) * 1000)));
            }
        }

        public string Describe() => string.Join("\n", Phones.Select(p =>
            $"  téléphone {p.Index} siège {p.Seat} : {p.Transport.State}, hôte {(Hosts[p.Index] != null ? "oui" : "non")}, " +
            $"groupe {p.Wave?.Wave} {p.Wave?.Phase}, vie des robots [{string.Join(" ", p.RobotHealth.Select(h => h.Key + ":" + h.Value))}], " +
            $"tirs {Bots[p.Index].Shots}/{Bots[p.Index].Hits} touches, tirs reçus {Bots[p.Index].Exposed} touchés / {Bots[p.Index].Blocked} bloqués, " +
            $"à terre {p.Downs}, relevé {p.Revives}, mort {p.Deaths}, erreurs [{string.Join(" ", p.Errors.Select(e => e.Key + ":" + e.Value))}]"));

        public void Dispose()
        {
            foreach (SquadPhone phone in Phones)
            {
                phone.Dispose();
                phone.Rpc.Dispose();
            }
        }

        internal static string Call(HttpRpcTransport rpc, string id, string json)
        {
            RpcReply reply = rpc.CallAsync(id, json, CancellationToken.None).Result;
            Assert.AreEqual(RpcStatus.Ok, reply.Status, id + " : " + reply.Detail);
            return reply.Body;
        }

        private void OnHostChanged(int index, bool local)
        {
            _becameHost[index] = local;
            if (!local && Hosts[index] != null)
            {
                FormerHosts.Add(Hosts[index]);
                Hosts[index] = null;
            }
        }

        private void Step()
        {
            _steps++;
            double now = Now;
            World.PlayerPosition = Hosted() is int h ? Bots[h].ToSquad.Apply(Bots[h].Camera) : World.PlayerPosition;
            for (int i = 0; i < Players; i++)
            {
                SquadPhone phone = Phones[i];
                SquadBot bot = Bots[i];
                phone.Pump(now);
                if (_becameHost[i] && Hosts[i] == null)
                {
                    Hosts[i] = new SquadHost(Config, bot, phone, 7000UL + (ulong)i, phone.LastMigration?.LastSnapshot);
                    _lastMigration = phone.LastMigration != null ? now : _lastMigration;
                }

                if (phone.Transport.State == MatchConnectionState.Disconnected)
                {
                    continue;
                }

                Dictionary<uint, Vector3> mates = Mates(phone, bot, now);
                bot.Step((float)StepSeconds, Seen(i, now), mates);
                if (Hosts[i] != null)
                {
                    var players = new List<RobotPlayerView> { new RobotPlayerView(phone.UserId, bot.Camera, phone.OwnStatus == PlayerStatus.Alive) };
                    players.AddRange(mates.Select(m => new RobotPlayerView(
                        phone.Transport.UserOfSeat(m.Key), m.Value, Status(phone, m.Key) == PlayerStatus.Alive)));
                    Hosts[i].Step((float)StepSeconds, players);
                }
            }

            Measure(now);
        }

        private int? Hosted()
        {
            for (int i = 0; i < Players; i++)
            {
                if (Hosts[i] != null && !Phones[i].IsOffline)
                {
                    return i;
                }
            }

            return null;
        }

        private static PlayerStatus Status(SquadPhone phone, uint seat) => phone.Status.TryGetValue(seat, out PlayerStatus s) ? s : PlayerStatus.Alive;

        /// <summary>Robots vus par le téléphone, repère local : sa simulation s'il est l'hôte, sinon les
        /// vues interpolées converties pour le rendu (<see cref="SquadFrames.ToLocal(RobotView, SquadTransform)"/>).</summary>
        private List<SeenRobot> Seen(int i, double now)
        {
            if (Hosts[i] != null)
            {
                return Hosts[i].Robots.Robots.Select(r => new SeenRobot(r.Id, r.Type, r.Position, r.State, Phones[i].Transport.SeatOf(r.TargetPlayerId), r.AimProgress)).ToList();
            }

            Dictionary<uint, RobotType> types = Phones[i].Wave?.Spawns.ToDictionary(s => s.RobotId, s => s.Type) ?? new Dictionary<uint, RobotType>();
            var views = new List<RobotView>();
            Phones[i].Remote.Robots.Sample(now, views);
            return views.Where(v => types.ContainsKey(v.Data.RobotId)).Select(v => SquadFrames.ToLocal(v, Bots[i].ToLocal))
                .Select(v => new SeenRobot(v.Data.RobotId, types[v.Data.RobotId], v.Position, v.Data.State, v.Data.TargetSeat, Compact.FromAimByte(v.Data.AimProgress))).ToList();
        }

        /// <summary>Caméras des coéquipiers présents dans le match, interpolées, par siège, dans le repère local.</summary>
        private static Dictionary<uint, Vector3> Mates(SquadPhone phone, SquadBot bot, double now)
        {
            var mates = new Dictionary<uint, Vector3>();
            IReadOnlyCollection<string> present = phone.Transport.MemberUserIds; // un coéquipier déconnecté n'est pas visé
            foreach (uint seat in phone.Remote.Teammates.Seats.ToList())
            {
                if (seat != phone.Seat && present.Contains(phone.Transport.UserOfSeat(seat)) && phone.Remote.Teammates.TrySample(seat, now, out TeammateView view))
                {
                    mates[seat] = SquadFrames.ToLocal(view, bot.ToLocal).Position;
                }
            }

            return mates;
        }

        /// <summary>
        /// Cohérence : chaque non-hôte affiche ses robots dans son repère local ; ramenés dans le repère
        /// de l'escouade par la VRAIE transformation de colocalisation, ils sont comparés aux robots de
        /// l'hôte (1) 150 ms plus tôt, retard d'interpolation de la section 5 (<see cref="ErrorsCm"/>),
        /// et (2) au pas de l'hôte que l'interpolateur dit rendre, d'après son horloge estimée
        /// (<see cref="ReconstructionCm"/>) : (1) compte en plus le retard de transport que l'horloge
        /// estimée ajoute aux 150 ms. Tous les 10 pas, hors des 2 s qui suivent une migration ou la
        /// reprise de ce téléphone.
        /// </summary>
        private void Measure(double now)
        {
            if (!(Hosted() is int host))
            {
                return;
            }

            if (host != _historyHost)
            {
                _history.Clear();
                _historyHost = host;
            }

            _history.Add((now, Hosts[host].Tick, Hosts[host].Robots.Robots.Where(r => r.State != RobotState.Destroyed).ToDictionary(r => r.Id, r => Hosts[host].SquadPosition(r))));
            _history.RemoveAll(h => h.Time < now - 1);
            if (_steps % 10 != 0 || now - _lastMigration < SettleAfterMigrationSeconds)
            {
                return;
            }

            for (int i = 0; i < Players; i++)
            {
                RemoteClock clock = Phones[i].Remote.Robots.Clock;
                if (i == host || Phones[i].Transport.State != MatchConnectionState.Connected || now - Phones[i].ReconnectedAt < SettleAfterMigrationSeconds || !clock.HasEstimate)
                {
                    continue;
                }

                double tick = (clock.ToRemote(now) - Interpolation.DelaySeconds) * Interpolation.TicksPerSecond;
                foreach (SeenRobot seen in Seen(i, now).Where(s => s.State != RobotState.Destroyed))
                {
                    Vector3 shown = SquadArena.LocalToSquad[i].Apply(seen.Position);
                    if (HostAt(h => h.Time, now - Interpolation.DelaySeconds, seen.Id) is Vector3 then)
                    {
                        ErrorsCm.Add(Vector3.Distance(shown, then) * 100);
                    }

                    if (HostAt(h => h.Tick, tick, seen.Id) is Vector3 rendered)
                    {
                        ReconstructionCm.Add(Vector3.Distance(shown, rendered) * 100);
                    }
                }
            }
        }

        /// <summary>Position d'un robot chez l'hôte, interpolée entre les deux pas qui encadrent <paramref name="at"/>.</summary>
        private Vector3? HostAt(Func<(double Time, uint Tick, Dictionary<uint, Vector3> Robots), double> key, double at, uint robot)
        {
            int after = _history.FindIndex(h => key(h) > at);
            if (after < 1 || !_history[after - 1].Robots.TryGetValue(robot, out Vector3 a) || !_history[after].Robots.TryGetValue(robot, out Vector3 b))
            {
                return null;
            }

            double from = key(_history[after - 1]);
            return Vector3.Lerp(a, b, (float)((at - from) / (key(_history[after]) - from)));
        }

        private sealed class StopwatchClock : IClock
        {
            private readonly Stopwatch _watch = Stopwatch.StartNew();

            public double ElapsedSeconds => _watch.Elapsed.TotalSeconds;
        }
    }
}
