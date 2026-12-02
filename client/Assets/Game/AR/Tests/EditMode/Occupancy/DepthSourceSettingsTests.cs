using System;
using Game.AR.Occupancy;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Réglages de la source de profondeur et filtre des images déjà vues. Sans Unity.</summary>
    public sealed class DepthSourceSettingsTests
    {
        [Test]
        public void SameDepthImageIsOnlyNewOnce()
        {
            var gate = new DepthFrameGate();
            Assert.IsTrue(gate.IsNew(12.5), "première image");
            Assert.IsTrue(gate.IsNew(12.5), "tant qu'elle n'est pas acceptée, elle reste à lire");
            gate.Accept(12.5);

            // Le rendu tourne à 60 Hz, la profondeur à 30 ou 15 Hz : la même image revient.
            Assert.IsFalse(gate.IsNew(12.5));
            Assert.IsFalse(gate.IsNew(12.5));
            Assert.IsTrue(gate.IsNew(12.533));
            gate.Accept(12.533);
            Assert.IsFalse(gate.IsNew(12.533));
            Assert.IsTrue(gate.IsNew(12.5), "un horodatage différent, même plus ancien, est une autre image");
        }

        [Test]
        public void ZeroTimestampIsATimestampAndNonNumericIsAlwaysNew()
        {
            var gate = new DepthFrameGate();
            Assert.IsTrue(gate.IsNew(0.0));
            gate.Accept(0.0);
            Assert.IsFalse(gate.IsNew(0.0));

            Assert.IsTrue(gate.IsNew(double.NaN));
            gate.Accept(double.NaN);
            Assert.IsTrue(gate.IsNew(double.NaN));
            Assert.IsTrue(gate.IsNew(0.0));
        }

        [Test]
        public void ResetForgetsTheLastImage()
        {
            var gate = new DepthFrameGate();
            gate.Accept(3.0);
            Assert.IsFalse(gate.IsNew(3.0));
            gate.Reset();
            Assert.IsTrue(gate.IsNew(3.0));
        }

        [Test]
        public void EveryNewImageTakesItsTurnByDefault()
        {
            Assert.AreEqual(1, new OccupancySettings().DepthFrameStep, "repli désactivé par défaut");
            var gate = new DepthFrameGate();
            for (int n = 0; n < 4; n++)
            {
                Assert.IsTrue(gate.IsNew(n));
                Assert.IsTrue(gate.TakeTurn(n));
                gate.Accept(n);
            }
        }

        [Test]
        public void FallbackReadsOneNewImageOutOfTwo()
        {
            var gate = new DepthFrameGate(new OccupancySettings { DepthFrameStep = 2 }.ValidatedCopy().DepthFrameStep);
            Assert.IsTrue(gate.IsNew(1.0));
            Assert.IsFalse(gate.TakeTurn(1.0), "première image nouvelle : sautée sans être lue");
            Assert.IsFalse(gate.IsNew(1.0), "une image sautée ne revient pas à l'image de rendu suivante");
            Assert.IsTrue(gate.IsNew(1.033));
            Assert.IsTrue(gate.TakeTurn(1.033), "la suivante est lue");
            Assert.IsTrue(gate.IsNew(1.033), "pas encore acceptée : la lecture peut échouer");
            gate.Accept(1.033);
            Assert.IsFalse(gate.IsNew(1.033));
            Assert.IsTrue(gate.IsNew(1.066));
            Assert.IsFalse(gate.TakeTurn(1.066));
            Assert.IsTrue(gate.IsNew(1.1));
            Assert.IsTrue(gate.TakeTurn(1.1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new DepthFrameGate(0));
        }

        [Test]
        public void DefaultsAreMetresForFloatsAndMillimetresForIntegers()
        {
            var settings = new DepthSourceSettings();
            Assert.AreEqual(1f, settings.Float32DepthUnit);
            Assert.AreEqual(0.001f, settings.Uint16DepthUnit);
            Assert.AreEqual(1, settings.PortraitClockwiseQuarterTurns);
        }

        [TestCase((byte)0, DepthConfidence.Low)]
        [TestCase((byte)1, DepthConfidence.Medium)]
        [TestCase((byte)2, DepthConfidence.High)]
        [TestCase((byte)255, DepthConfidence.High)]
        public void ConfidenceWithFloatDepthHasThreeLevels(byte raw, DepthConfidence expected)
        {
            Assert.AreEqual(expected, new DepthSourceSettings().Classify(raw, true));
        }

        [TestCase((byte)0, DepthConfidence.Low)]
        [TestCase((byte)84, DepthConfidence.Low)]
        [TestCase((byte)85, DepthConfidence.Medium)]
        [TestCase((byte)169, DepthConfidence.Medium)]
        [TestCase((byte)170, DepthConfidence.High)]
        [TestCase((byte)255, DepthConfidence.High)]
        public void ConfidenceWithIntegerDepthIsCutInThirds(byte raw, DepthConfidence expected)
        {
            Assert.AreEqual(expected, new DepthSourceSettings().Classify(raw, false));
        }

        [Test]
        public void SettingsOutOfDomainAreRejectedAndCopyIsIndependent()
        {
            Assert.Throws<ArgumentException>(() => new DepthSourceSettings { Uint16DepthUnit = 0f }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new DepthSourceSettings { Float32DepthUnit = float.NaN }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new DepthSourceSettings { Float32DepthUnit = float.PositiveInfinity }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new DepthSourceSettings { Uint16MediumConfidence = 200 }.ValidatedCopy());
            Assert.Throws<ArgumentException>(() => new DepthSourceSettings { PortraitClockwiseQuarterTurns = 4 }.ValidatedCopy());

            var settings = new DepthSourceSettings { Uint16HighConfidence = 200 };
            DepthSourceSettings copy = settings.ValidatedCopy();
            settings.Uint16HighConfidence = 250;
            Assert.AreEqual(DepthConfidence.High, copy.Classify(210, false));
        }
    }
}
