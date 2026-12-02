using System.Numerics;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>État du match vu par un téléphone.</summary>
    public sealed class SquadMatchStateTests
    {
        [Test]
        public void A_new_wave_forgets_robot_health_but_the_same_wave_keeps_it()
        {
            var state = new SquadMatchState();
            state.Handle(new WaveStateMessage { Wave = 1, Phase = MatchPhase.Encounter }, 1);
            state.Handle(new ServerFrameMessage { RobotsDamaged = new[] { new RobotDamagedMessage { RobotId = 3, Health = 40 } } }, 1);
            state.Handle(new WaveStateMessage { Wave = 1, Phase = MatchPhase.Encounter }, 1);
            Assert.AreEqual(40, state.RobotHealth[3]);
            state.Handle(new WaveStateMessage { Wave = 2, Phase = MatchPhase.Scanning }, 1);
            Assert.IsEmpty(state.RobotHealth);
            Assert.AreEqual(2u, state.Wave.Wave);
        }

        [Test]
        public void Only_robot_shots_at_the_local_seat_are_kept()
        {
            var state = new SquadMatchState();
            state.Handle(Frame(fire: new[] { Fire(1, 2), Fire(2, 1), Fire(3, 2) }), 2);
            Assert.AreEqual(2, state.IncomingFire.Count);
            Assert.AreEqual(1u, state.IncomingFire.Dequeue().RobotId);
            state.Handle(Frame(fire: new[] { Fire(4, 0) }), 0);
            Assert.AreEqual(1, state.IncomingFire.Count, "siège inconnu : rien n'est gardé");
            state.AddOwnFire(Fire(5, 2));
            Assert.AreEqual(2, state.IncomingFire.Count);
        }

        [Test]
        public void Kills_damage_downed_and_scores_follow_the_server()
        {
            var state = new SquadMatchState();
            state.Handle(new ServerFrameMessage
            {
                Players = new[] { new PlayerStateMessage { Seat = 2, Position = new Vector3(1, 1.6f, 2) }, new PlayerStateMessage { Seat = 0, Position = Vector3.One } },
                RobotsDamaged = new[] { new RobotDamagedMessage { RobotId = 1, Health = -5 } },
                Kills = new[] { new KillConfirmedMessage { RobotId = 2, BySeat = 2 } },
                Downed = new[] { new DownedStateMessage { Seat = 1, RemainingMs = 45000 }, new DownedStateMessage { Seat = 3, RemainingMs = 0 } },
                Scores = new[] { new ScoreUpdateMessage { Seat = 2, Health = 70 } },
            }, 1);
            Assert.AreEqual(0, state.RobotHealth[1], "vie jamais négative");
            Assert.AreEqual(0, state.RobotHealth[2]);
            Assert.AreEqual(2u, state.NewKills[0].RobotId);
            Assert.AreEqual(PlayerStatus.Downed, state.StatusOf(1));
            Assert.AreEqual(PlayerStatus.Recovering, state.StatusOf(3), "à terre sans relève : mort, récupération");
            Assert.AreEqual(PlayerStatus.Alive, state.StatusOf(2));
            Assert.AreEqual(70, state.HealthOf(2, 100));
            Assert.AreEqual(100, state.HealthOf(4, 100));
            Assert.AreEqual(new Vector3(1, 1.6f, 2), state.Cameras[2]);
            Assert.AreEqual(1, state.Cameras.Count, "un joueur sans siège n'a pas de caméra");

            state.Handle(Frame(downed: new[] { new DownedStateMessage { Seat = 1, RemainingMs = 20000, ReviveProgress = 1f } }), 1);
            Assert.AreEqual(PlayerStatus.Alive, state.StatusOf(1), "relevé");
            Assert.IsEmpty(state.NewKills, "les kills ne valent que pour la trame qui les porte");

            state.Handle(Frame(scores: new[] { new ScoreUpdateMessage { Seat = 3, Health = 100 } }), 1);
            Assert.AreEqual(PlayerStatus.Alive, state.StatusOf(3), "fin de la récupération : vie pleine");
        }

        [Test]
        public void The_last_host_migration_is_kept()
        {
            var state = new SquadMatchState();
            var migration = new HostMigrationMessage { NewHostSeat = 2, LastSnapshot = new RobotSnapshotMessage { Tick = 9 } };
            state.Handle(migration, 1);
            Assert.AreSame(migration, state.LastMigration);
        }

        private static RobotFireIntentMessage Fire(uint robot, uint seat) => new RobotFireIntentMessage { RobotId = robot, TargetSeat = seat, ShotSeq = robot };

        private static ServerFrameMessage Frame(RobotFireIntentMessage[] fire = null, DownedStateMessage[] downed = null, ScoreUpdateMessage[] scores = null) => new ServerFrameMessage
        {
            FireIntents = fire ?? new RobotFireIntentMessage[0], Downed = downed ?? new DownedStateMessage[0], Scores = scores ?? new ScoreUpdateMessage[0],
        };
    }
}
