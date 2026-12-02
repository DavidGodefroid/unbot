using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>
    /// Écran de fin de série (#328) : le record annoncé est celui que le serveur a validé, et
    /// « score non enregistré » ne parle que d'un score qui ne le sera pas. Serveur à réponses
    /// programmées : composition imposée, récompense acceptée, refusée ou perdue.
    /// </summary>
    public sealed class RecordScreenTests
    {
        private const long ProfileBest = 4;

        private static readonly RobotType[] Scout = { RobotType.Scout };

        private static readonly RobotType[] ScoutAndBrute = { RobotType.Scout, RobotType.Brute };

        private static BackendResult<EncounterReward> Accepted(long streakScore, float multiplier)
        {
            return BackendResult<EncounterReward>.Success(new EncounterReward
            {
                Points = 10,
                XpTotal = streakScore,
                Level = 1,
                StreakScore = streakScore,
                Multiplier = multiplier,
            });
        }

        private static BackendResult<EncounterReward> Refused(BackendErrorCode code) => BackendResult<EncounterReward>.Failure(code);

        [Test]
        public void A_first_scout_then_a_death_in_the_same_group_is_a_record_to_confirm_then_confirmed()
        {
            // Relevé B1 : la part enregistrée lue à la mort ne comptait pas le groupe de la mort.
            var game = new Game(new[] { ScoutAndBrute }, Accepted(10, 1f));
            game.ScoreThenDie();
            Assert.AreEqual(StreakRecord.Pending, game.Feed.LastStreakRecord);
            int version = game.Feed.LastStreakVersion;

            game.Step();
            Assert.AreEqual(StreakRecord.Confirmed, game.Feed.LastStreakRecord);
            Assert.AreEqual(TextKey.RecoveryRecord, StreakFeed.RecordKeyOf(game.Feed.LastStreakRecord));
            Assert.AreNotEqual(version, game.Feed.LastStreakVersion, "l'écran de fin de série se refait");
        }

        [Test]
        public void A_record_streak_of_21_points_whose_first_answer_was_lost_is_announced()
        {
            // Relevé B1 : réponse au groupe 1 perdue, mort au groupe 2 ; le serveur rend 21.
            var game = new Game(new[] { Scout, ScoutAndBrute }, Refused(BackendErrorCode.Offline), Accepted(21, 1f));
            game.ClearScoutGroup();
            game.ScoreThenDie();
            Assert.AreEqual(21, game.Sim.LastStreakScore);
            Assert.AreEqual(StreakRecord.Pending, game.Feed.LastStreakRecord);

            game.Step();
            Assert.AreEqual(StreakRecord.Confirmed, game.Feed.LastStreakRecord);
        }

        [Test]
        public void A_record_confirmed_after_the_death_is_the_one_the_next_streak_must_beat()
        {
            // Relevé B2 : série 1 = 21, confirmée après la mort ; série 2 = 10, confirmée avant sa mort
            // (groupe d'Éclaireur accepté, mort sous une Brute), n'est pas un record.
            var game = new Game(
                new[] { Scout, ScoutAndBrute, Scout, new[] { RobotType.Brute } },
                Refused(BackendErrorCode.Offline),
                Accepted(21, 1f),
                Accepted(10, 1.1f),
                Accepted(10, 1f));
            game.ClearScoutGroup();
            game.ScoreThenDie();
            game.Step();
            Assert.AreEqual(21, game.Sim.BestStreakScore);

            Assert.IsTrue(game.StepUntil(() => game.Sim.EncounterPhase == EncounterPhase.Active, 120));
            game.ClearScoutGroup();
            Assert.AreEqual(10, game.Sim.ConfirmedStreakScore);
            game.ScoreThenDie();
            Assert.AreEqual(StreakRecord.None, game.Feed.LastStreakRecord, "10 ne bat pas 21");
            game.Step();
            Assert.AreEqual(10, game.Sim.LastStreakRecordedScore);
            Assert.AreEqual(StreakRecord.None, game.Feed.LastStreakRecord);
            Assert.IsNull(StreakFeed.RecordKeyOf(game.Feed.LastStreakRecord));
        }

        [TestCase(BackendErrorCode.None, false)]
        [TestCase(BackendErrorCode.Offline, false)]
        [TestCase(BackendErrorCode.Implausible, true)]
        public void Score_not_recorded_is_not_shown_after_an_online_death_awaiting_its_answer(BackendErrorCode answer, bool unrecordedAfter)
        {
            // Relevé C1 : « score non enregistré » s'affichait après chaque mort en ligne jusqu'à la réponse.
            var game = new Game(new[] { ScoutAndBrute }, answer == BackendErrorCode.None ? Accepted(10, 1f) : Refused(answer));
            game.ScoreThenDie();
            Assert.AreEqual(10, game.Hud.LastStreakScore);
            Assert.IsFalse(game.Hud.LastStreakUnrecorded, "réponse attendue : rien ne dit que le score ne sera pas enregistré");

            game.Step();
            Assert.AreEqual(unrecordedAfter, game.Hud.LastStreakUnrecorded);
        }

        /// <summary>Partie solo : le serveur délivre <c>groups</c> dans l'ordre (le dernier se répète) et
        /// répond <c>answers</c> aux résumés, dans l'ordre (le dernier se répète).</summary>
        private sealed class Game
        {
            private readonly FakePlayerPose _pose;

            public Game(RobotType[][] groups, params BackendResult<EncounterReward>[] answers)
            {
                var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) };
                _pose = new FakePlayerPose(room.PlayerPosition);
                room.Follow(_pose);
                var backend = new ScriptedBackend(groups, answers);
                Sim = new GameSimulation(SimRig.Balance, room, _pose, 1UL, backend, new GameSimulationOptions { BestStreakScore = ProfileBest });
                Feed = new StreakFeed(Settings, Sim);
                Hud = new HudModel(SimRig.Balance, Settings, Sim, room, _pose);
                Assert.IsTrue(StepUntil(() => Sim.EncounterPhase == EncounterPhase.Active, 10));
            }

            public PresentationSettings Settings { get; } = new PresentationSettings();

            public GameSimulation Sim { get; }

            public StreakFeed Feed { get; }

            public HudModel Hud { get; }

            public void Step(PlayerInput input = default)
            {
                Sim.Step(input);
                Hud.Update(Sim.Events, (float)GameSimulation.StepSeconds, false, 60f);
                Feed.Update(Sim.Events, (float)GameSimulation.StepSeconds);
                Sim.ClearEvents();
            }

            public bool StepUntil(Func<bool> condition, double seconds)
            {
                for (int i = SimRig.Steps(seconds); i > 0 && !condition(); i--)
                {
                    Step();
                }

                return condition();
            }

            /// <summary>Détruit l'Éclaireur du groupe en cours, attend sa réponse puis le groupe suivant.</summary>
            public void ClearScoutGroup()
            {
                DestroyScout();
                Assert.IsTrue(StepUntil(() => Sim.EncounterPhase == EncounterPhase.Intermission, 1));
                Assert.IsTrue(StepUntil(() => Sim.EncounterPhase == EncounterPhase.Active, 45));
            }

            /// <summary>Détruit l'Éclaireur, puis le joueur immobile meurt sous les tirs de la Brute.</summary>
            public void ScoreThenDie()
            {
                DestroyScout();
                Assert.IsTrue(StepUntil(() => Sim.Phase == GameState.Recovering, 180));
            }

            private void DestroyScout()
            {
                for (int i = SimRig.Steps(30); i > 0; i--)
                {
                    Robot scout = null;
                    foreach (Robot robot in Sim.Robots)
                    {
                        scout = robot.Type == RobotType.Scout && robot.State != RobotState.Destroyed ? robot : scout;
                    }

                    if (scout == null)
                    {
                        return;
                    }

                    bool fire = scout.State != RobotState.Arriving && i % 2 == 0;
                    _pose.LookAt(RobotBody.WeakPointOf(scout.Config, scout.Position));
                    Step(new PlayerInput(triggerHeld: fire, triggerPressed: fire));
                }

                Assert.Fail("Éclaireur encore en vie après 30 s");
            }
        }

        private sealed class ScriptedBackend : IBackend
        {
            private readonly RobotType[][] _groups;
            private readonly BackendResult<EncounterReward>[] _answers;
            private int _requests, _summaries;

            public ScriptedBackend(RobotType[][] groups, BackendResult<EncounterReward>[] answers)
            {
                (_groups, _answers) = (groups, answers);
            }

            public bool IsOnline => true;

            public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken)
            {
                RobotType[] group = _groups[Math.Min(_requests++, _groups.Length - 1)];
                var robots = new List<EncounterRobot>();
                foreach (RobotType type in group)
                {
                    robots.Add(new EncounterRobot { RobotId = (uint)(robots.Count + 1), Type = type });
                }

                var encounter = new Encounter { EncounterId = "scripted-" + _requests, Seed = 7, ThreatLevel = 1, Wave = 1, Robots = robots };
                return Task.FromResult(BackendResult<Encounter>.Success(encounter));
            }

            public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken)
            {
                return Task.FromResult(_answers[Math.Min(_summaries++, _answers.Length - 1)]);
            }

            public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken) => Fail<PlayerProfile>();

            public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken) => Fail<CellInfo>();

            public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => Fail<SquadTicket>();

            public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => Fail<SquadTicket>();

            public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken) => Fail<LeaderboardPage>();

            private static Task<BackendResult<T>> Fail<T>()
                where T : class
            {
                return Task.FromResult(BackendResult<T>.Failure(BackendErrorCode.Unknown));
            }
        }
    }
}
