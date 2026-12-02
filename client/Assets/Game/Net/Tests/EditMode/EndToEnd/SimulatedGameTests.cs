using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Net.Tests.EndToEnd
{
    /// <summary>
    /// Le scénario complet du solo (section 5) : <c>GameSimulation</c> pilotée par
    /// <c>SimulatedPlayer</c>, branchée sur <see cref="RpcBackend"/> et un vrai serveur. La partie
    /// est jouée EN TEMPS RÉEL : le serveur refuse un combat plus long que le temps écoulé depuis
    /// la demande de rencontre. Ignoré sans <c>UNBOT_E2E_URL</c>.
    /// </summary>
    public sealed class SimulatedGameTests
    {
        private const int Groups = 3;
        private const double MaxSeconds = 300;

        [Test]
        public void SimulatedPlayerPlaysAStreakCreditedByTheRealServer()
        {
            using (HttpRpcTransport transport = RealServerTests.Connect())
            {
                var backend = new RpcBackend(transport);
                PlayerProfile profile = RealServerTests.Ok(backend.GetProfileAsync(CancellationToken.None));
                BalanceConfig config = RealServerTests.Balance;
                FakeWorldGeometry geometry = FakeWorldGeometry.LivingRoom();
                var pose = new FakePlayerPose(geometry.PlayerPosition);
                var options = new GameSimulationOptions { Cell = RealServerTests.Cell, TotalXp = profile.Xp, BestStreakScore = profile.BestStreak };
                var simulation = new GameSimulation(config, geometry, pose, 19UL, backend, options);
                var player = new SimulatedPlayer(simulation, pose, geometry, config, 2019UL);
                var sent = new List<string>();
                var rewards = new List<GameEvent>();
                int offline = 0;
                int deaths = 0;
                long kills = 0;

                var clock = Stopwatch.StartNew();
                long steps = 0;
                while (rewards.Count < Groups && deaths == 0 && offline == 0 && clock.Elapsed.TotalSeconds < MaxSeconds)
                {
                    for (long due = (long)(clock.Elapsed.TotalSeconds * GameSimulation.StepsPerSecond); steps < due; steps++)
                    {
                        simulation.Step(player.Next());
                        foreach (GameEvent e in simulation.Events)
                        {
                            switch (e.Kind)
                            {
                                case GameEventKind.GroupEnded when simulation.IsEncounterCredited && simulation.LastSummary.Kills.Count > 0:
                                    sent.Add(RpcCodec.Encode(simulation.LastSummary));
                                    kills += simulation.LastSummary.Kills.Count;
                                    break;
                                case GameEventKind.RewardReceived:
                                    rewards.Add(e);
                                    string answer = e.Flag ? RpcCodec.Encode(simulation.LastReward) : simulation.LastBackendError.ToString();
                                    TestContext.WriteLine("t=" + clock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s\n  entrée : " + sent[sent.Count - 1] + "\n  sortie : " + answer);
                                    break;
                                case GameEventKind.GroupStarted:
                                    TestContext.WriteLine("t=" + clock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s groupe " + e.Id + " : " + e.Amount + " robot(s) placé(s), " + e.Detail + " non placé(s)");
                                    break;
                                case GameEventKind.PlayingOffline:
                                    offline++;
                                    break;
                                case GameEventKind.PlayerDied:
                                    deaths++;
                                    break;
                            }
                        }

                        simulation.ClearEvents();
                    }

                    Thread.Sleep(2);
                }

                string last = sent.Count > 0 ? sent[sent.Count - 1] : "(aucun résumé)";
                Assert.AreEqual(0, offline, "toutes les rencontres devaient venir du serveur");
                Assert.AreEqual(0, deaths, "le joueur simulé est mort : scénario à revoir");
                Assert.AreEqual(Groups, rewards.Count, "récompenses reçues en " + MaxSeconds + " s ; phase " + simulation.EncounterPhase + ", dernier résumé : " + last);
                long points = 0;
                foreach (GameEvent reward in rewards)
                {
                    Assert.IsTrue(reward.Flag, "le serveur a refusé un résumé du joueur simulé (code " + (BackendErrorCode)reward.Detail + ").\ndernière entrée : " + last);
                    points += reward.Amount;
                }

                // « wave » n'est pas vérifié ici : le serveur ne compte un groupe dans la série que si
                // tous les robots délivrés sont détruits, et le salon simulé n'en place qu'une partie.
                Assert.AreEqual(points, simulation.LastReward.StreakScore, "la série du serveur cumule les points des rencontres créditées");
                Assert.AreEqual(0, backend.PendingCompletionCount);
                Assert.IsTrue(backend.IsOnline);
                PlayerProfile after = RealServerTests.Ok(backend.GetProfileAsync(CancellationToken.None));
                Assert.AreEqual(simulation.LastReward.XpTotal, after.Xp, "le profil du serveur porte l'expérience créditée");
                Assert.AreEqual(kills, after.TotalKills);
                Assert.Greater(after.Xp, profile.Xp);
            }
        }
    }
}
