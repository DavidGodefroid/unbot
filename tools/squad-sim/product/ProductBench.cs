using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Net;
using Game.Net.Json;
using Game.Net.Match;
using Game.Net.Tests.EndToEnd;
using Game.Net.Tests.Squad;
using NUnit.Framework;

namespace Game.App.SquadBench
{
    /// <summary>
    /// Le banc sur le code du produit : quatre <see cref="ProductPhone"/> dans une escouade du VRAI serveur,
    /// joués en temps réel à 30 pas par seconde sur le thread du test. À chaque pas et pour chaque téléphone
    /// encore dans le match : son pilote décide caméra et entrées, puis <see cref="SquadSession.Step"/> fait
    /// tout le reste (réception, hôte, tirs, envoi), comme <c>SquadRuntime</c>. Mesures : robots placés et
    /// objets proposés par chaque hôte, écart entre robots affichés par les non-hôtes et ceux de l'hôte
    /// 150 ms plus tôt, octets de chaque téléphone.
    /// </summary>
    internal sealed class ProductBench : IDisposable
    {
        public const int Players = 4;
        private const double StepSeconds = 1.0 / 30;
        private const double SettleSeconds = 2;

        private readonly StopwatchClock _clock = new StopwatchClock();
        private readonly List<(double Time, uint Tick, Dictionary<uint, Vector3> Robots)> _history = new List<(double, uint, Dictionary<uint, Vector3>)>();
        private int _historyHost = -1;
        private double _lastHostChange = double.NegativeInfinity;
        private const BindingFlags AllDeclared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static bool _compiled;
        private long _steps;

        private ProductBench(FakeWorldGeometry yard)
        {
            Config = BalanceLoader.LoadFromDirectory(FindBalance());
            Yard = yard ?? SquadArena.Build();
            InYard = yard == null;
        }

        /// <summary>Vrai dans la cour commune des quatre scénarios (<see cref="SquadArena"/>), faux dans une autre géométrie.</summary>
        public bool InYard { get; }

        public BalanceConfig Config { get; }

        public FakeWorldGeometry Yard { get; }

        public List<ProductPhone> Phones { get; } = new List<ProductPhone>();

        public List<ProductPilot> Pilots { get; } = new List<ProductPilot>();

        public string MatchId { get; private set; }

        public double Now => _clock.ElapsedSeconds;

        /// <summary>Téléphones qui ont été hôtes, dans l'ordre.</summary>
        public List<int> HostHistory { get; } = new List<int>();

        /// <summary>Robots placés par un hôte (<c>PlacementReport.robots</c>) : robot, téléphone, heure du banc.</summary>
        public List<(uint Robot, int Phone, double At)> Placed { get; } = new List<(uint, int, double)>();

        /// <summary>Objets proposés ou posés par un hôte (<c>PlacementReport.pickups</c>).</summary>
        public List<PickupData> Proposed { get; } = new List<PickupData>();

        public int Resumed { get; private set; }

        /// <summary>Robots repris du dernier instantané par chaque téléphone devenu hôte.</summary>
        public Dictionary<int, int> ResumedBy { get; } = new Dictionary<int, int>();

        /// <summary>Retards de la boucle sur son horaire de 30 pas par seconde : (heure du banc, retard en s), au-delà de 50 ms.</summary>
        public List<(double At, double Late)> Stalls { get; } = new List<(double, double)>();

        public List<double> ErrorsCm { get; } = new List<double>();

        /// <summary>Heure du banc de chaque mesure de <see cref="ErrorsCm"/>.</summary>
        public List<double> ErrorTimes { get; } = new List<double>();

        public List<double> ReconstructionCm { get; } = new List<double>();

        public static ProductBench Open(FakeWorldGeometry yard = null)
        {
            string url = Environment.GetEnvironmentVariable("UNBOT_E2E_URL");
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("UNBOT_SQUAD_PG")))
            {
                Assert.Ignore("UNBOT_E2E_URL ou UNBOT_SQUAD_PG absent : banc lancé seulement par tools/squad-sim/run.sh.");
            }

            string key = Environment.GetEnvironmentVariable("UNBOT_E2E_SERVER_KEY");
            var bench = new ProductBench(yard);
            bench.WarmUp();
            string token = null;
            for (int i = 0; i < Players; i++)
            {
                var rpc = new HttpRpcTransport(url, key, "squadbench-" + Guid.NewGuid().ToString("N"));
                Assert.AreEqual(RpcStatus.Ok, rpc.AuthenticateAsync(CancellationToken.None).Result.Status);
                var phone = new ProductPhone(i, rpc, bench._clock, bench.Config, bench.Yard, 7000UL + (ulong)i);
                bench.Phones.Add(phone);
                if (i == 0)
                {
                    JsonValue squad = JsonValue.Parse(Call(rpc, "rpc_create_squad", "{\"cell\":\"891fb466257ffff\"}"));
                    bench.MatchId = squad.Get("match_id").AsString();
                    token = squad.Get("join_token").AsString();
                }
                else
                {
                    Call(rpc, "rpc_join_squad", "{\"join_token\":\"" + token + "\"}");
                    token = JsonValue.Parse(Call(bench.Phones[0].Rpc, "rpc_create_squad", "{}")).Get("join_token").AsString(); // usage unique (ADR 0011)
                }

                Assert.IsTrue(phone.JoinAsync(bench.MatchId, i == 0).Wait(15000), "entrée dans le match en 15 s");
                phone.Transport.Reconnected += () => phone.ReconnectedAt = bench.Now;
                bench.Pilots.Add(new ProductPilot(phone, SquadArena.Homes[i], 1000UL + (ulong)i));
            }

            bench.RunUntil(() => bench.Phones.All(p => p.Seat != 0 && p.Session.State.Wave?.Wave == 1), 15, "sièges et premier groupe connus de chacun");
            return bench;
        }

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
                double late = Now - (_steps * StepSeconds);
                if (late > 0.05)
                {
                    Stalls.Add((Now, late));
                }

                Thread.Sleep(Math.Max(0, (int)(-late * 1000)));
            }
        }

        /// <summary>Le téléphone qui simule les robots et joue encore, ou null.</summary>
        public int? Host()
        {
            for (int i = 0; i < Players; i++)
            {
                if (Phones[i].Session.IsHost && !Phones[i].IsOffline && !Phones[i].ReturnedToSolo)
                {
                    return i;
                }
            }

            return null;
        }

        public string Describe() => string.Join("\n", Phones.Select(p =>
            $"  téléphone {p.Index} siège {p.Seat} : {p.Transport.State}, hôte {(p.Session.IsHost ? "oui" : "non")}, " +
            $"groupe {p.Session.State.Wave?.Wave} {p.Session.State.Wave?.Phase}, vie des robots [{string.Join(" ", p.Session.State.RobotHealth.Select(h => h.Key + ":" + h.Value))}], " +
            $"pressions {Pilots[p.Index].Presses}, vie {p.Session.Health}, à terre {p.Seen.Downs}, relevé {p.Seen.Revives}, " +
            $"objets reçus {p.Seen.Grants.Count(g => g.Seat == p.Seat)}, erreurs [{string.Join(" ", p.Seen.Errors.Select(e => e.Key + ":" + e.Value))}]" +
            (p.Session.IsHost ? $", robots simulés [{string.Join(" ", p.Session.HostSimulation.Poses.Select(r => $"{r.RobotId}:{r.State}@{r.Position.X:F1},{r.Position.Z:F1}"))}]" : string.Empty)));

        public void Dispose()
        {
            foreach (ProductPhone phone in Phones)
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

        private void Step()
        {
            _steps++;
            double now = Now;
            if (Host() is int h)
            {
                Yard.PlayerPosition = Phones[h].ToSquad.Apply(Pilots[h].Eye); // la grille suit l'hôte
            }

            for (int i = 0; i < Players; i++)
            {
                ProductPhone phone = Phones[i];
                if (phone.ReturnedToSolo)
                {
                    continue; // l'application a quitté l'escouade
                }

                bool wasHost = phone.Session.IsHost;
                (Pose camera, WeaponInput input) = Pilots[i].Decide((float)StepSeconds);
                phone.Session.Step((float)StepSeconds, now, camera, input);
                phone.Seen.TrackOwn(phone.Session.OwnStatus);
                Record(i, wasHost, now);
            }

            Measure(now);
        }

        private void Record(int i, bool wasHost, double now)
        {
            SquadSession session = Phones[i].Session;
            if (session.IsHost && !wasHost)
            {
                HostHistory.Add(i);
                Resumed += session.Resumed;
                ResumedBy[i] = (ResumedBy.TryGetValue(i, out int before) ? before : 0) + session.Resumed;
                _lastHostChange = now;
            }

            PlacementReportMessage report = session.HostSimulation?.Placement;
            if (report == null || Phones[i].Transport.State != MatchConnectionState.Connected)
            {
                return;
            }

            Placed.AddRange(report.Robots.Select(r => (r.RobotId, i, now)));
            Proposed.AddRange(report.Pickups);
        }

        /// <summary>Comme l'ancien banc : chaque non-hôte connecté, tous les 10 pas, hors des 2 s qui suivent un
        /// changement d'hôte ou sa reprise ; robots affichés (repère local) ramenés dans celui de l'escouade.</summary>
        private void Measure(double now)
        {
            if (!(Host() is int host))
            {
                return;
            }

            if (host != _historyHost)
            {
                _history.Clear();
                _historyHost = host;
            }

            SquadHostSimulation sim = Phones[host].Session.HostSimulation;
            _history.Add((now, sim.Tick, sim.Poses.Where(r => r.State != RobotState.Destroyed).ToDictionary(r => r.RobotId, r => r.Position)));
            _history.RemoveAll(e => e.Time < now - 1);
            if (_steps % 10 != 0 || now - _lastHostChange < SettleSeconds)
            {
                return;
            }

            for (int i = 0; i < Players; i++)
            {
                ProductPhone phone = Phones[i];
                RemoteClock clock = phone.Seen.Entities.Robots.Clock;
                if (i == host || phone.Transport.State != MatchConnectionState.Connected || now - phone.ReconnectedAt < SettleSeconds || !clock.HasEstimate)
                {
                    continue;
                }

                double tick = (clock.ToRemote(now) - Interpolation.DelaySeconds) * Interpolation.TicksPerSecond;
                foreach (SquadRobotView seen in phone.Session.Robots.Where(r => r.Pose.State != RobotState.Destroyed))
                {
                    Vector3 shown = phone.ToSquad.Apply(seen.Pose.Position);
                    if (HostAt(e => e.Time, now - Interpolation.DelaySeconds, seen.Pose.RobotId) is Vector3 then)
                    {
                        ErrorsCm.Add(Vector3.Distance(shown, then) * 100);
                        ErrorTimes.Add(now);
                    }

                    if (HostAt(e => e.Tick, tick, seen.Pose.RobotId) is Vector3 rendered)
                    {
                        ReconstructionCm.Add(Vector3.Distance(shown, rendered) * 100);
                    }
                }
            }
        }

        private Vector3? HostAt(Func<(double Time, uint Tick, Dictionary<uint, Vector3> Robots), double> key, double at, uint robot)
        {
            int after = _history.FindIndex(e => key(e) > at);
            if (after < 1 || !_history[after - 1].Robots.TryGetValue(robot, out Vector3 a) || !_history[after].Robots.TryGetValue(robot, out Vector3 b))
            {
                return null;
            }

            double from = key(_history[after - 1]);
            return Vector3.Lerp(a, b, (float)((at - from) / (key(_history[after]) - from)));
        }

        /// <summary>
        /// Les quatre téléphones partagent un seul fil : au début du premier combat d'un processus, la compilation
        /// à la volée de tout ce qui sert pour la première fois (hôte, codec, robots, interpolation) gelait les
        /// quatre 0,3 à 0,5 s, et chaque non-hôte datait ensuite en retard les messages reçus pendant ce gel
        /// (p95 de 19 à 96 cm sur les 5 premières secondes), ce qu'un téléphone réel ne fait pas. Une fois par
        /// processus, toutes les méthodes de Game.Core, Game.Net, Game.App et du banc sont compilées d'avance
        /// (environ 0,3 s) ; puis un placement à blanc sur une simulation jetable.
        /// </summary>
        private void WarmUp()
        {
            if (!_compiled)
            {
                _compiled = true;
                foreach (Assembly assembly in new[] { typeof(SquadHostSimulation).Assembly, typeof(MatchTransport).Assembly, typeof(SquadSession).Assembly, typeof(ProductBench).Assembly })
                {
                    foreach (MethodInfo method in assembly.GetTypes().Where(t => !t.ContainsGenericParameters).SelectMany(t => t.GetMethods(AllDeclared)))
                    {
                        if (!method.IsAbstract && !method.ContainsGenericParameters && method.GetMethodBody() != null)
                        {
                            RuntimeHelpers.PrepareMethod(method.MethodHandle);
                        }
                    }
                }
            }

            var sim = new SquadHostSimulation(Config, Yard, 1, 1);
            var spawns = Enumerable.Range(1, 12).Select(n => new RobotSpawnData { RobotId = (uint)n, Type = (RobotType)(n % 4) }).ToArray();
            sim.ApplyWave(new WaveStateMessage { Wave = 1, Phase = MatchPhase.Encounter, Spawns = spawns });
            var seats = SquadArena.Homes.Select((h, n) => new SquadSeatState((uint)n + 1, "u" + n, true, PlayerStatus.Alive, h + new Vector3(0, SquadArena.StandingEye, 0))).ToList();
            for (int n = 0; n < 30; n++)
            {
                sim.Step((float)StepSeconds, seats);
            }
        }

        private static string FindBalance()
        {
            for (var dir = new DirectoryInfo(Environment.GetEnvironmentVariable("UNBOT_ROOT") ?? AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "balance", "schema")))
                {
                    return Path.Combine(dir.FullName, "balance");
                }
            }

            throw new DirectoryNotFoundException("balance/ introuvable : définir UNBOT_ROOT.");
        }

        private sealed class StopwatchClock : IClock
        {
            private readonly Stopwatch _watch = Stopwatch.StartNew();

            public double ElapsedSeconds => _watch.Elapsed.TotalSeconds;
        }
    }
}
