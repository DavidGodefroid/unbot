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
        readonly FakeColocalizationLink _link = new FakeColocalizationLink();

        [Test]
        public void HostPublishesItsCodeAtAFixedRateWhileShowingIt()
        {
            // Temps binaires exacts : images de 1/32 s, une publication par 1/8 s.
            const double step = 1.0 / 32.0;
            var host = new HostColocalization(_link, null, new ColocalizationSettings { HostSendInterval = 0.125f });
            var camera = new Pose(new Vector3(0f, 1.4f, 0f), Quaternion.Identity);
            host.Tick(0.0, true, camera, Vector3.Zero, Vector2.Zero);
            Assert.AreEqual(0, _link.Sent.Count, "code non affiché");
            Assert.IsFalse(host.AskToHoldStill);

            host.ShowCode();
            Assert.IsTrue(host.AskToHoldStill, "accéléromètre encore muet");
            for (int i = 0; i < 30; i++)
            {
                host.Stillness.Add(i * step, new Vector3(0f, -1f, 0f));
                host.Tick(i * step, i < 25, camera, new Vector3(0f, -0.055f, -0.008f), Vector2.Zero);
            }

            // 25 images suivies (0 à 0,75 s), une publication toutes les 4 images : 7.
            Assert.AreEqual(7, _link.Sent.Count);
            Assert.IsFalse(_link.Sent[0].Still);
            Assert.IsTrue(_link.Sent[6].Still, "immobile depuis 0,5 s");
            Assert.IsFalse(host.AskToHoldStill);
            Assert.AreEqual(1.345f, _link.Sent[6].CodeInSquad.Position.Y, 1e-5f);

            host.HideCode();
            host.Tick(2.0, true, camera, Vector3.Zero, Vector2.Zero);
            Assert.AreEqual(7, _link.Sent.Count);
            Assert.AreEqual(ColocalizationState.Aligned, host.State);
            var p = new Pose(new Vector3(1f, 0f, 2f), Quaternion.Identity);
            Assert.AreEqual(p.Position, host.LocalToSquad(p).Position);
            Assert.AreEqual(p.Position, host.SquadToLocal(p.Position));
        }
    }
}
