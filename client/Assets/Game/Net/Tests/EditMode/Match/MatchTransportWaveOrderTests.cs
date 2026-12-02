using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Game.Core.Contracts;
using Game.Core.Testing;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>
    /// Le serveur envoie <c>WaveState</c> (Intermission) avant la <c>ServerFrame</c> du même pas qui porte
    /// le dernier <c>KillConfirmed</c> : le consommateur doit voir le kill avant la fin du groupe.
    /// </summary>
    public sealed class MatchTransportWaveOrderTests
    {
        private ManualClock _clock;
        private FakeMatchSocket _socket;
        private MatchTransport _transport;

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock(10);
            _socket = new FakeMatchSocket("moi", "autre");
            _transport = new MatchTransport(_socket, _clock);
            _transport.JoinAsync("m1", CancellationToken.None).GetAwaiter().GetResult();
        }

        [Test]
        public void LastKillOfTheStepComesBeforeTheEndOfTheWave()
        {
            _socket.Receive(new WaveStateMessage { Phase = MatchPhase.Intermission, Wave = 1 });
            _socket.Receive(new HostMigrationMessage { NewHostUserId = "autre" }); // arrivé après : reste après
            _socket.Receive(new ServerFrameMessage { Tick = 90, Kills = new[] { new KillConfirmedMessage { RobotId = 12 } } });

            CollectionAssert.AreEqual(
                new[] { MatchOpCode.ServerFrame, MatchOpCode.WaveState, MatchOpCode.HostMigration },
                Received().Select(m => m.OpCode));
        }

        [Test]
        public void EndOfWaveWithoutAFrameLeavesAfterOneServerStep()
        {
            _socket.Receive(new WaveStateMessage { Phase = MatchPhase.Intermission, Wave = 1 });
            Assert.IsEmpty(Received(), "retenue en attendant la trame du même pas");
            _clock.Advance(MatchProtocol.ServerStepSeconds);
            Assert.AreEqual(MatchOpCode.WaveState, Received().Single().OpCode);
        }

        [Test]
        public void OtherWaveStatesKeepTheirOrder()
        {
            _socket.Receive(new WaveStateMessage { Phase = MatchPhase.Encounter, Wave = 2 });
            _socket.Receive(new ServerFrameMessage { Tick = 91 });
            CollectionAssert.AreEqual(new[] { MatchOpCode.WaveState, MatchOpCode.ServerFrame }, Received().Select(m => m.OpCode));
        }

        [Test]
        public void HeldEndOfWaveIsNotLostOnAResume()
        {
            _socket.Receive(new WaveStateMessage { Phase = MatchPhase.Intermission, Wave = 1 });
            _socket.Drop();
            _clock.Advance(0.01);
            _transport.Update(); // reprise immédiate : rien ne reste retenu de l'ancienne connexion
            Assert.AreEqual(MatchOpCode.WaveState, Received().Single().OpCode);
        }

        private List<IMatchMessage> Received()
        {
            var received = new List<IMatchMessage>();
            while (_transport.TryReceive(out ReceivedMatchMessage m))
            {
                received.Add(m.Message);
            }

            return received;
        }
    }
}
