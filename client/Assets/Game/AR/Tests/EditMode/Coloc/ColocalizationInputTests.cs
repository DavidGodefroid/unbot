using System;
using System.Numerics;
using Game.AR.Coloc;
using Game.Core.Contracts;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Ce que la session du nouveau joueur reçoit du réseau : taille du code, émetteur,
    /// valeurs aberrantes, et ce qu'elle rend à Game.App (version, événement).</summary>
    public sealed class ColocalizationInputTests
    {
        const double Frame = 1.0 / 30.0;

        FakeColocalizationLink _link;
        FakeServerClock _clock;
        ColocalizationSession _session;
        double _now;

        [SetUp]
        public void SetUp()
        {
            _link = new FakeColocalizationLink();
            _clock = new FakeServerClock();
            _session = new ColocalizationSession(_link, _clock, _clock);
            _now = 10.0;
        }

        HostCodeSample Sample(Pose code, float side = 0.062f, string from = FakeServerClock.Host, double dateOffset = 0.0) =>
            new HostCodeSample(code, true, (ulong)Math.Round(((_now + dateOffset) * 1000.0) + _clock.OffsetMs), side, from);

        void Run(int frames, bool codeSeen = true)
        {
            for (int i = 0; i < frames; i++)
            {
                _now += Frame;
                _link.Inbox.Enqueue(Sample(ColocTestKit.CodeInH()));
                _session.Tick(_now, codeSeen, ColocTestKit.CodeInJ());
            }
        }

        [Test]
        public void QrSideIsKnownOnlyOnceTheHostHasSpoken()
        {
            // ADR 0011, point 3 : le nouveau joueur attend le premier échantillon de l'hôte avant
            // d'enregistrer l'image de référence, ARKit exigeant sa taille physique.
            _session.Start(_now);
            _session.Tick(_now, false, default);
            Assert.AreEqual(0f, _session.QrSideMetres);
            _link.Inbox.Enqueue(Sample(ColocTestKit.CodeInH(), 0.05f, "intrus"));
            _session.Tick(_now, false, default);
            Assert.AreEqual(0f, _session.QrSideMetres, "un autre joueur ne donne pas la taille");
            _link.Inbox.Enqueue(Sample(ColocTestKit.CodeInH()));
            _session.Tick(_now, false, default);
            Assert.AreEqual(0.062f, _session.QrSideMetres);
            Assert.AreEqual(ColocalizationStep.WaitingForCode, _session.Step);
        }

        [Test]
        public void SamplesNotFromTheCurrentHostOrAberrantAreCountedAndDropped()
        {
            _session.Start(_now);
            Pose code = ColocTestKit.CodeInH();
            _link.Inbox.Enqueue(Sample(code, from: "intrus"));
            _link.Inbox.Enqueue(Sample(code, from: null));
            _link.Inbox.Enqueue(Sample(new Pose(new Vector3(float.NaN, 0f, 0f), code.Rotation)));
            _link.Inbox.Enqueue(Sample(new Pose(code.Position, default)));
            _link.Inbox.Enqueue(Sample(code, float.NaN));
            _link.Inbox.Enqueue(Sample(code, 0f));
            _link.Inbox.Enqueue(Sample(code, float.PositiveInfinity));
            _link.Inbox.Enqueue(Sample(code, dateOffset: 1.0));
            _session.Tick(_now, true, ColocTestKit.CodeInJ());
            Assert.AreEqual(8, _session.InvalidSamples);
            Assert.AreEqual(0, _session.Observations);
            Assert.AreEqual(ColocalizationStep.WaitingForStillHost, _session.Step);

            // Hôte inconnu (SquadRoster pas encore reçu) : rien n'est accepté.
            _clock.HostUserId = null;
            _link.Inbox.Enqueue(Sample(code));
            _session.Tick(_now, true, ColocTestKit.CodeInJ());
            Assert.AreEqual(9, _session.InvalidSamples);
            Assert.AreEqual(0f, _session.QrSideMetres);
        }

        [Test]
        public void StartWithANonFiniteTimeExpiresInsteadOfWaitingForever()
        {
            _session.Start(double.NaN);
            Run(1);
            Assert.AreEqual(ColocalizationStep.TimedOut, _session.Step);
            _session.Start(_now);
            _session.Tick(double.NaN, true, ColocTestKit.CodeInJ());
            Assert.AreEqual(ColocalizationStep.TimedOut, _session.Step);
        }

        [Test]
        public void EachNewTransformBumpsTheVersionAndRaisesTheEvent()
        {
            int raised = 0;
            _session.TransformChanged += s => raised++;
            Assert.AreEqual(0, _session.Version);
            _session.Start(_now);
            Run(25);
            Assert.AreEqual(ColocalizationStep.Aligned, _session.Step);
            Assert.AreEqual(1, _session.Version);
            Assert.AreEqual(1, raised);
            _session.Start(_now);
            Run(25);
            Assert.AreEqual(2, _session.Version);
            Assert.AreEqual(2, raised);
            Assert.AreEqual(ColocalizationState.Aligned, _session.State);
            Assert.Throws<ArgumentNullException>(() => new ColocalizationSession(_link, null, _clock));
            Assert.Throws<ArgumentNullException>(() => new ColocalizationSession(_link, _clock, null));
        }
    }
}
