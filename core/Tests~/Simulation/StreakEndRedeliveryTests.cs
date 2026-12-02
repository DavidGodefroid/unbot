using System;
using System.Linq;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>
    /// ADR 0007. Défauts corrigés, reproduits par la relecture de l'ADR 0006 avec un client non modifié :
    /// (1) réponse perdue : le serveur ouvre X, la réponse se perd, le joueur meurt dans un groupe local ;
    /// au retour X est redélivrée et créditée dans la série close (salon, graine 61 : série serveur 189,
    /// meilleur 189, plus longue série réellement jouée 146) ; (2) réponse tardive : même chose quand la
    /// réponse arrive après le délai de garde de 10 s. Le serveur simulé applique ici <c>StreakEnded</c>
    /// aussi à une redélivrance (ADR 0007, point 1). Invariants vérifiés à CHAQUE pas : le meilleur score
    /// et la série du serveur ne dépassent jamais la plus longue série réellement jouée ; après une mort,
    /// la série locale ne dépasse jamais ce qui a été marqué depuis.
    /// </summary>
    public class StreakEndRedeliveryTests
    {
        private static readonly string[] Rooms = { "salon", "couloir", "rue" };

        public static TheoryData<string, ulong> TenSeedsPerRoom()
        {
            var data = new TheoryData<string, ulong>();
            foreach (string room in Rooms)
            {
                for (ulong seed = 61; seed < 71; seed++)
                {
                    data.Add(room, seed);
                }
            }

            return data;
        }

        private static FakeWorldGeometry Room(string room)
        {
            return room == "salon" ? FakeWorldGeometry.LivingRoom()
                : room == "couloir" ? FakeWorldGeometry.Corridor()
                : FakeWorldGeometry.Street();
        }

        /// <summary>Partie surveillée : points et robots réellement marqués depuis la dernière mort, plus
        /// longue série réellement jouée, et les invariants contrôlés après chaque pas.</summary>
        private sealed class Watched
        {
            public Watched(string room, ulong seed, bool oldServer)
            {
                World = new SimWorld(Room(room), seed);
                World.Backend.RedeliversOpenEncounter = true;
                World.Backend.ReplaysSummaries = true;
                World.Backend.IgnoresStreakEnded = oldServer;
                string label = $"{room} graine {seed}";
                World.AfterStep = () =>
                {
                    foreach (GameEvent e in World.Sim.Events)
                    {
                        if (e.Kind == GameEventKind.RobotDestroyed)
                        {
                            PointsSinceDeath += e.Amount;
                            KillsSinceDeath++;
                            LongestStreak = Math.Max(LongestStreak, PointsSinceDeath);
                        }
                        else if (e.Kind == GameEventKind.PlayerDied)
                        {
                            PointsSinceDeath = 0;
                            KillsSinceDeath = 0;
                            Deaths++;
                        }
                    }

                    GameSimulation sim = World.Sim;
                    FakeBackend server = World.Backend;
                    Assert.True(sim.BestStreakScore <= LongestStreak, $"{label} : meilleur score local {sim.BestStreakScore} > plus longue série jouée {LongestStreak}");
                    Assert.True(sim.PredictedBestStreakScore <= LongestStreak, $"{label} : meilleur score prédit {sim.PredictedBestStreakScore} > plus longue série jouée {LongestStreak}");
                    if (Deaths > 0)
                    {
                        Assert.True(sim.StreakScore <= PointsSinceDeath, $"{label} : série locale {sim.StreakScore} > {PointsSinceDeath} points marqués depuis la mort");
                        Assert.True(sim.StreakKills <= KillsSinceDeath, $"{label} : {sim.StreakKills} robots dans la série locale > {KillsSinceDeath} détruits depuis la mort");
                    }

                    if (!oldServer)
                    {
                        Assert.True(server.BestStreakScore <= LongestStreak, $"{label} : meilleur score serveur {server.BestStreakScore} > plus longue série jouée {LongestStreak}");
                        Assert.True(server.StreakScore <= LongestStreak, $"{label} : série serveur {server.StreakScore} > plus longue série jouée {LongestStreak}");
                    }
                };
            }

            public SimWorld World { get; }

            public long PointsSinceDeath { get; private set; }

            public int KillsSinceDeath { get; private set; }

            public long LongestStreak { get; private set; }

            public int Deaths { get; private set; }

            /// <summary>Joue en ligne jusqu'à une série créditée et confirmée d'au moins 7 robots, entre deux groupes.</summary>
            public void OnlineStreak()
            {
                Assert.True(World.PlayUntil(
                    () => World.Sim.EncounterPhase == EncounterPhase.Intermission && World.Sim.StreakKills >= 7
                        && World.Backend.StreakKills == World.Sim.StreakKills && World.Backend.StreakScore == World.Sim.RecordedStreakScore,
                    900));
            }

            /// <summary>Coupure, puis mort dans un groupe local : le joueur ne se défend plus.</summary>
            public void DieOffline()
            {
                int deaths = Deaths;
                World.Backend.Mode = FakeBackendMode.Offline;
                Assert.True(World.PlayUntil(() => (World.Sim.EncounterPhase == EncounterPhase.Active && !World.Sim.IsEncounterCredited) || Deaths > deaths, 180));
                Assert.True(World.StepUntil(() => Deaths > deaths, 400));
                Assert.True(World.Sim.StreakEndUndeclared);
            }

            /// <summary>Six minutes de jeu, puis attente du repos : entre deux groupes, plus rien en attente.</summary>
            public void PlayThenSettle()
            {
                World.Play(SimWorld.Steps(360));
                int quiet = 0;
                Assert.True(World.PlayUntil(
                    () =>
                    {
                        bool now = World.Sim.EncounterPhase == EncounterPhase.Intermission && World.Sim.UnconfirmedXp == 0
                            && !World.Sim.StreakEndUndeclared && World.Backend.PendingResponses == 0 && World.Backend.QueuedSummaries == 0;
                        quiet = now ? quiet + 1 : 0;
                        return quiet >= 15;
                    },
                    600));
            }

            /// <summary>Une fois réconcilié, l'état local est celui du serveur.</summary>
            public void AssertSameAsServer(bool streakToo = true)
            {
                if (streakToo)
                {
                    Assert.Equal(World.Backend.StreakScore, World.Sim.RecordedStreakScore);
                    Assert.Equal(World.Backend.StreakKills, World.Sim.StreakKills);
                    Assert.Equal(World.Backend.Multiplier, World.Sim.Multiplier);
                    Assert.Equal(World.Backend.BestStreakScore, World.Sim.BestStreakScore);
                }

                Assert.Equal(World.Backend.TotalXp, World.Sim.TotalXp);
                Assert.Equal(World.Backend.TotalXp, World.Sim.ConfirmedXp);
                Assert.Equal(World.Backend.Level, World.Sim.Level);
                Assert.Equal(0, World.Sim.UnconfirmedXp);
            }
        }

        [Theory]
        [MemberData(nameof(TenSeedsPerRoom))]
        public void A_lost_answer_then_a_death_offline_never_inflates_the_server_streak(string room, ulong seed)
        {
            var game = new Watched(room, seed, oldServer: false);
            game.OnlineStreak();

            // Le serveur ouvre la rencontre suivante ; sa réponse se perd : groupe local, puis mort.
            game.World.Backend.LosesEncounterResponses = 1;
            int delivered = game.World.Backend.Delivered.Count;
            Assert.True(game.World.PlayUntil(() => game.World.Sim.EncounterPhase == EncounterPhase.Active && !game.World.Sim.IsEncounterCredited, 120));
            Assert.Equal(delivered + 1, game.World.Backend.Delivered.Count);
            int declared = game.World.Backend.StreakEndsDeclared;
            game.DieOffline();

            // Retour : la série du serveur est terminée, même si la rencontre perdue est redélivrée.
            game.World.Backend.Mode = FakeBackendMode.Online;
            Assert.True(game.World.PlayUntil(() => game.World.Backend.StreakEndsDeclared > declared, 300), "série serveur jamais terminée");
            Assert.True(game.World.Backend.Redeliveries >= 1);

            game.World.Step();
            Assert.False(game.World.Sim.StreakEndUndeclared);

            // Une seule déclaration pour une seule mort hors connexion : la série jouée depuis n'est pas close à tort.
            game.PlayThenSettle();
            Assert.Equal(declared + 1, game.World.Backend.StreakEndsDeclared);
            game.AssertSameAsServer();
        }

        [Theory]
        [MemberData(nameof(TenSeedsPerRoom))]
        public void A_late_answer_then_a_death_offline_never_inflates_the_server_streak(string room, ulong seed)
        {
            var game = new Watched(room, seed, oldServer: false);
            game.OnlineStreak();

            // Réponse au bout de 20 s, après le délai de garde de 10 s : groupe local, puis mort.
            game.World.Backend.LatencySteps = 20 * GameSimulation.StepsPerSecond;
            Assert.True(game.World.PlayUntil(() => game.World.Sim.EncounterPhase == EncounterPhase.Active && !game.World.Sim.IsEncounterCredited, 120));
            game.World.Backend.LatencySteps = 0;
            int declared = game.World.Backend.StreakEndsDeclared;
            game.DieOffline();

            game.World.Backend.Mode = FakeBackendMode.Online;
            Assert.True(game.World.PlayUntil(() => game.World.Backend.StreakEndsDeclared > declared, 300), "série serveur jamais terminée");
            Assert.True(game.World.Backend.Redeliveries >= 1);

            game.World.Step();
            Assert.False(game.World.Sim.StreakEndUndeclared);

            // Une seule déclaration pour une seule mort hors connexion : la série jouée depuis n'est pas close à tort.
            game.PlayThenSettle();
            Assert.Equal(declared + 1, game.World.Backend.StreakEndsDeclared);
            game.AssertSameAsServer();
        }

        [Theory]
        [MemberData(nameof(TenSeedsPerRoom))]
        public void With_a_server_that_ignores_the_declaration_the_local_streak_never_goes_back_up(string room, ulong seed)
        {
            // Serveur qui ne lit jamais StreakEnded : sa série continue, la série locale n'en reprend rien
            // (contrôlé à chaque pas par Watched), même une fois la déclaration acquittée.
            var game = new Watched(room, seed, oldServer: true);
            game.OnlineStreak();
            game.World.Backend.LosesEncounterResponses = 1;
            Assert.True(game.World.PlayUntil(() => game.World.Sim.EncounterPhase == EncounterPhase.Active && !game.World.Sim.IsEncounterCredited, 120));
            game.DieOffline();

            game.World.Backend.Mode = FakeBackendMode.Online;
            int rewards = game.World.Of(GameEventKind.RewardReceived).Count(e => e.Flag);
            Assert.True(game.World.PlayUntil(() => game.World.Of(GameEventKind.RewardReceived).Count(e => e.Flag) > rewards, 300));
            Assert.Equal(0, game.World.Backend.StreakEndsDeclared);
            Assert.False(game.World.Sim.StreakEndUndeclared);

            game.PlayThenSettle();
            game.AssertSameAsServer(streakToo: false);
        }

        [Theory]
        [MemberData(nameof(TenSeedsPerRoom))]
        public void Once_the_declaration_is_answered_a_garbled_reward_is_made_up_by_the_next_one(string room, ulong seed)
        {
            // ADR 0007, point 4. Reproduction : après une mort hors connexion déclarée, une récompense lue en
            // erreur Unknown alors que le serveur l'avait créditée laissait la série locale durablement plus
            // basse que celle du serveur (57 parties sur 57).
            var game = new Watched(room, seed, oldServer: false);
            game.OnlineStreak();
            game.DieOffline();
            game.World.Backend.Mode = FakeBackendMode.Online;
            Assert.True(game.World.PlayUntil(
                () => !game.World.Sim.StreakEndUndeclared && game.World.Sim.EncounterPhase == EncounterPhase.Intermission
                    && game.World.Sim.StreakKills >= 2 && game.World.Backend.PendingResponses == 0,
                600));
            int deaths = game.Deaths;

            game.World.Backend.GarblesRewards = 1;
            int garbled = game.World.Of(GameEventKind.RewardReceived).Count(e => !e.Flag);
            Assert.True(game.World.PlayUntil(() => game.World.Of(GameEventKind.RewardReceived).Count(e => !e.Flag) > garbled, 300));
            int credited = game.World.Of(GameEventKind.RewardReceived).Count(e => e.Flag);
            Assert.True(game.World.PlayUntil(() => game.World.Of(GameEventKind.RewardReceived).Count(e => e.Flag) > credited, 300));

            if (game.Deaths == deaths)
            {
                Assert.Equal(game.World.Backend.StreakScore, game.World.Sim.RecordedStreakScore);
                Assert.Equal(game.World.Backend.StreakKills, game.World.Sim.StreakKills);
            }

            game.PlayThenSettle();
            game.AssertSameAsServer();
        }

        [Fact]
        public void An_answer_to_a_request_sent_before_a_death_unknown_to_the_server_is_not_played_but_asked_again()
        {
            // ADR 0007, point 3. Mort dans une rencontre créditée ; la réponse à son résumé tarde (délai de
            // garde porté à 10 minutes pour ce cas). La demande suivante part sans StreakEnded. Puis la
            // récompense arrive illisible (Unknown) : rien ne dit que le serveur a appris la mort. La
            // rencontre rendue à cette demande n'est pas jouée : la demande est refaite en portant le champ.
            var died = new TaskCompletionSource<BackendResult<EncounterReward>>();
            var second = new TaskCompletionSource<BackendResult<Encounter>>();
            Encounter fresh = StubBackend.Encounter("b", 11, RobotType.Scout);
            var backend = new StubBackend();
            backend.OnRequest = request => backend.Requests.Count switch
            {
                1 => Task.FromResult(BackendResult<Encounter>.Success(StubBackend.Encounter("a", 7, RobotType.Brute, RobotType.Brute))),
                2 => second.Task,
                _ => Task.FromResult(BackendResult<Encounter>.Success(fresh)),
            };
            backend.OnComplete = summary => died.Task;
            var world = new SimWorld(SimWorld.OpenRoom(), backend: backend, options: new GameSimulationOptions { BackendTimeoutSeconds = 600 });

            world.StartFirstGroup();
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.PlayerDied) == 1, 300));
            Assert.True(world.StepUntil(() => backend.Requests.Count == 2, 120));
            Assert.False(backend.Requests[1].StreakEnded);
            Assert.False(world.Sim.StreakEndUndeclared);

            died.SetResult(BackendResult<EncounterReward>.Failure(BackendErrorCode.Unknown));
            world.Step();
            Assert.True(world.Sim.StreakEndUndeclared);
            Assert.Equal(EncounterPhase.Requesting, world.Sim.EncounterPhase);

            second.SetResult(BackendResult<Encounter>.Success(fresh));
            int groups = world.Count(GameEventKind.GroupStarted);
            world.Step();
            Assert.Equal(groups, world.Count(GameEventKind.GroupStarted));
            Assert.Equal(3, backend.Requests.Count);
            Assert.True(backend.Requests[2].StreakEnded);

            // Le serveur redélivre la même rencontre à la demande qui déclare : elle est jouée, créditée.
            world.Step();
            Assert.Equal(groups + 1, world.Count(GameEventKind.GroupStarted));
            Assert.True(world.Sim.IsEncounterCredited);
            Assert.False(world.Sim.StreakEndUndeclared);
            Assert.Equal(3, backend.Requests.Count);
        }
    }
}
