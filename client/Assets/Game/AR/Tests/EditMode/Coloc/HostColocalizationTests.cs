using System;
using System.Numerics;
using Game.AR.Coloc;
using Game.Core.Contracts;
using NUnit.Framework;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>Côté hôte : publication de la pose du code, « ne bougez pas », identité.</summary>
    public sealed class HostColocalizationTests
    {
        // Temps binaires exacts : images de 1/32 s, une publication par 1/8 s.
        const double Step = 1.0 / 32.0;

        FakeColocalizationLink _link;
        FakeServerClock _clock;

        [SetUp]
        public void SetUp()
        {
            // NUnit garde la même instance pour tous les tests de la classe.
            _link = new FakeColocalizationLink();
            _clock = new FakeServerClock();
        }

        static Pose Camera(float yawDegrees = 0f) =>
            new Pose(new Vector3(0f, 1.4f, 0f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDegrees * ColocTestKit.Degree));

        [Test]
        public void HostPublishesItsCodeAtAFixedRateWhileShowingIt()
        {
            var host = new HostColocalization(_link, _clock, null, new ColocalizationSettings { HostSendInterval = 0.125f });
            host.Tick(0.0, true, Camera(), Vector3.Zero, Vector2.Zero);
            Assert.AreEqual(0, _link.Sent.Count, "code non affiché");
            Assert.IsFalse(host.AskToHoldStill);

            host.ShowCode(0.062f);
            Assert.IsTrue(host.AskToHoldStill, "accéléromètre encore muet");
            for (int i = 0; i < 30; i++)
            {
                host.Stillness.Add(i * Step, new Vector3(0f, -1f, 0f));
                host.Tick(i * Step, i < 25, Camera(), new Vector3(0f, -0.055f, -0.008f), Vector2.Zero);
                if (i == 24)
                {
                    Assert.IsFalse(host.AskToHoldStill);
                }
            }

            // 25 images suivies (0 à 0,75 s), une publication toutes les 4 images : 7.
            Assert.AreEqual(7, _link.Sent.Count);
            Assert.IsFalse(_link.Sent[0].Still);
            Assert.IsTrue(_link.Sent[6].Still, "immobile depuis 0,5 s");
            Assert.IsTrue(host.AskToHoldStill, "suivi perdu : la pose ne dit plus rien");
            Assert.AreEqual(1.345f, _link.Sent[6].CodeInSquad.Position.Y, 1e-5f);
            Assert.AreEqual(0.062f, _link.Sent[6].QrSideMetres, "ADR 0011, point 3");
            Assert.AreEqual(750UL + 1_000_000UL, _link.Sent[6].ServerTimeMs, "date de l'image à l'horloge du serveur");

            host.HideCode();
            host.Tick(2.0, true, Camera(), Vector3.Zero, Vector2.Zero);
            Assert.AreEqual(7, _link.Sent.Count);
            Assert.AreEqual(ColocalizationState.Aligned, host.State);
            var p = new Pose(new Vector3(1f, 0f, 2f), Quaternion.Identity);
            Assert.AreEqual(p.Position, host.LocalToSquad(p).Position);
            Assert.AreEqual(p.Position, host.SquadToLocal(p.Position));
        }

        [TestCase(5f)]
        [TestCase(10f)]
        public void HostTurningSlowlyIsNotStillThoughItsAccelerometerIs(float degreesPerSecond)
        {
            // Une rotation autour de la verticale ne bouge pas la gravité dans les axes du
            // téléphone : seul le détecteur sur la pose AR la voit (ADR 0011, point 4).
            var host = new HostColocalization(_link, _clock, null, new ColocalizationSettings { HostSendInterval = 0.125f });
            host.ShowCode(0.062f);
            for (int i = 0; i < 64; i++)
            {
                host.Stillness.Add(i * Step, new Vector3(0f, -1f, 0f));
                host.Tick(i * Step, true, Camera((float)(degreesPerSecond * i * Step)), Vector3.Zero, Vector2.Zero);
            }

            Assert.IsTrue(host.Stillness.IsStill, "accéléromètre immobile");
            Assert.IsFalse(host.IsStill);
            Assert.IsTrue(host.AskToHoldStill);
            Assert.IsFalse(_link.Sent.Exists(s => s.Still));

            // L'hôte s'arrête : immobile 0,5 s plus tard.
            float last = (float)(degreesPerSecond * 63 * Step);
            for (int i = 64; i < 64 + 17; i++)
            {
                host.Stillness.Add(i * Step, new Vector3(0f, -1f, 0f));
                host.Tick(i * Step, true, Camera(last), Vector3.Zero, Vector2.Zero);
            }

            Assert.IsTrue(host.IsStill);
            Assert.IsTrue(_link.Sent[_link.Sent.Count - 1].Still);
        }

        [Test]
        public void WithoutClockEstimateTheDateIsZeroAndSideIsChecked()
        {
            _clock.Known = false;
            var host = new HostColocalization(_link, _clock);
            Assert.Throws<ArgumentOutOfRangeException>(() => host.ShowCode(0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => host.ShowCode(float.NaN));
            Assert.Throws<ArgumentNullException>(() => new HostColocalization(_link, null));
            host.ShowCode(0.05f);
            host.Tick(1.0, true, Camera(), Vector3.Zero, Vector2.Zero);
            Assert.AreEqual(0UL, _link.Sent[0].ServerTimeMs);
            Assert.AreEqual(0.05f, _link.Sent[0].QrSideMetres);
        }
    }
}
