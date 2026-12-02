using System.Numerics;
using Game.AR.Coloc;
using Game.Core.Contracts;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Machine d'états de la colocalisation du nouveau joueur.</summary>
    public sealed class ColocalizationSessionTests
    {
        const double Frame = 1.0 / 30.0;

        readonly FakeColocalizationLink _link = new FakeColocalizationLink();
        readonly FakeServerClock _clock = new FakeServerClock();
        double _now;

        /// <summary>Une image : l'hôte publie (immobile ou non), le joueur voit le code ou non.</summary>
        void Run(ColocalizationSession session, int frames, bool hostStill = true, bool codeSeen = true, bool hostPublishes = true)
        {
            for (int i = 0; i < frames; i++)
            {
                _now += Frame;
                if (hostPublishes)
                {
                    _link.Inbox.Enqueue(new HostCodeSample(ColocTestKit.CodeInH(), hostStill, 0, 0.1f, FakeServerClock.Host));
                }

                session.Tick(_now, codeSeen, ColocTestKit.CodeInJ());
            }
        }

        [Test]
        public void SoloSessionIsTheIdentity()
        {
            var session = new ColocalizationSession(_link, _clock, _clock);
            Assert.AreEqual(ColocalizationStep.Idle, session.Step);
            Assert.AreEqual(ColocalizationState.NotAligned, session.State);
            Run(session, 20);
            Assert.AreEqual(ColocalizationStep.Idle, session.Step, "rien sans Start");
            var p = new Vector3(1f, 2f, 3f);
            Assert.AreEqual(p, session.LocalToSquad(p));
        }

        [Test]
        public void TenStableImagesAlignTheTwoFrames()
        {
            var session = new ColocalizationSession(_link, _clock, _clock);
            session.Start(_now);
            Assert.AreEqual(ColocalizationState.Aligning, session.State);
            Run(session, 9);
            Assert.AreEqual(ColocalizationStep.Observing, session.Step);
            Assert.AreEqual(9, session.Observations);
            Run(session, 1);
            Assert.AreEqual(ColocalizationStep.Aligned, session.Step);
            Assert.AreEqual(ColocalizationState.Aligned, session.State);

            foreach (Vector3 p in ColocTestKit.RingAround(ColocTestKit.CodeInJ().Position, 5f))
            {
                Assert.Less(Vector3.Distance(ColocTestKit.TrueJToH.Apply(p), session.LocalToSquad(p)), 1e-3f);
                Assert.Less(Vector3.Distance(p, session.SquadToLocal(session.LocalToSquad(p))), 1e-3f);
            }

            Pose code = session.LocalToSquad(ColocTestKit.CodeInJ());
            Assert.Less(Vector3.Distance(ColocTestKit.CodeInH().Position, code.Position), 1e-3f);
            Assert.Less(Vector3.Distance(ColocTestKit.CodeInJ().Position, session.SquadToLocal(code).Position), 1e-3f);
        }

        [Test]
        public void CodeOutOfViewOrMovingHostHoldsTheObservations()
        {
            var session = new ColocalizationSession(_link, _clock, _clock);
            session.Start(_now);
            Run(session, 3, codeSeen: false);
            Assert.AreEqual(ColocalizationStep.WaitingForCode, session.Step);
            Assert.AreEqual(0, session.Observations);

            Run(session, 5);
            Assert.AreEqual(5, session.Observations);
            Run(session, 2, codeSeen: false);
            Assert.AreEqual(5, session.Observations, "code perdu un instant : observations gardées");

            Run(session, 1, hostStill: false);
            Assert.AreEqual(ColocalizationStep.WaitingForStillHost, session.Step);
            Assert.AreEqual(0, session.Observations, "l'hôte a bougé : tout est à refaire");
            Run(session, 9);
            Assert.AreEqual(ColocalizationStep.Observing, session.Step);
            Run(session, 1);
            Assert.AreEqual(ColocalizationStep.Aligned, session.Step);
        }

        [Test]
        public void SilentHostIsWaitedFor()
        {
            var session = new ColocalizationSession(_link, _clock, _clock);
            session.Start(_now);
            Run(session, 5);
            Run(session, 14, codeSeen: false, hostPublishes: false);
            Assert.AreEqual(5, session.Observations, "0,47 s sans nouvelle : encore valable");
            Run(session, 2, codeSeen: false, hostPublishes: false);
            Assert.AreEqual(0, session.Observations);
            Run(session, 1, hostPublishes: false);
            Assert.AreEqual(ColocalizationStep.WaitingForStillHost, session.Step);
        }

        [Test]
        public void InconsistentWindowIsRejectedAndRetried()
        {
            var session = new ColocalizationSession(_link, _clock, _clock);
            session.Start(_now);
            for (int i = 0; i < 10; i++)
            {
                _now += Frame;
                _link.Inbox.Enqueue(new HostCodeSample(ColocTestKit.CodeInH(), true, 0, 0.1f, FakeServerClock.Host));
                Pose seen = ColocTestKit.CodeInJ();
                var shifted = new Pose(seen.Position + new Vector3(i % 2 == 0 ? 0.04f : -0.04f, 0f, 0f), seen.Rotation);
                session.Tick(_now, true, shifted);
            }

            Assert.AreEqual(1, session.RejectedWindows);
            Assert.AreEqual(ColocalizationStep.Observing, session.Step);
            Assert.AreEqual(0, session.Observations);
            Run(session, 10);
            Assert.AreEqual(ColocalizationStep.Aligned, session.Step);
        }

        [Test]
        public void TimeoutFailsAndResyncKeepsThePreviousAlignment()
        {
            var session = new ColocalizationSession(_link, _clock, _clock, new ColocalizationSettings { Timeout = 2f });
            session.Start(_now);
            Run(session, 61, codeSeen: false);
            Assert.AreEqual(ColocalizationStep.TimedOut, session.Step);
            Assert.AreEqual(ColocalizationState.NotAligned, session.State);

            session.Start(_now);
            Run(session, 10);
            Assert.AreEqual(ColocalizationStep.Aligned, session.Step);
            YawTransform first = session.Transform;

            // Resynchroniser : la transformation précédente sert pendant l'attente et après un échec.
            session.Start(_now);
            Assert.AreEqual(ColocalizationState.Aligning, session.State);
            Assert.AreEqual(first.Yaw, session.Transform.Yaw);
            Run(session, 61, codeSeen: false);
            Assert.AreEqual(ColocalizationStep.TimedOut, session.Step);
            Assert.AreEqual(ColocalizationState.Aligned, session.State);
            Assert.AreEqual(first.Translation, session.Transform.Translation);
        }
    }
}
