using System.Numerics;
using Game.AR.TierD;
using NUnit.Framework;

namespace Game.AR.Tests.TierD
{
    /// <summary>Fond caméra et caméra masquée du niveau D (ADR 0016). Sans Unity.</summary>
    public sealed class CameraBackgroundTests
    {
        static void AreClose(Vector2 expected, Vector2 actual, string message)
        {
            Assert.Less(Vector2.Distance(expected, actual), 1e-4f, $"{message} : attendu {expected}, obtenu {actual}");
        }

        [Test]
        public void AnUprightImageOfTheScreenAspectFillsTheScreenAsIs()
        {
            UvAffine uv = CameraBackgroundLayout.Compute(1080, 2400, 0, false, 1080, 2400);
            AreClose(Vector2.Zero, uv.Apply(Vector2.Zero), "bas gauche");
            AreClose(Vector2.One, uv.Apply(Vector2.One), "haut droit");
        }

        [Test]
        public void ALandscapeSensorTurnedAQuarterClockwiseFillsAPortraitScreen()
        {
            // Image 1920 × 1080 tournée d'un quart de tour : 1080 × 1920 à l'écran, écran 1080 × 2400
            // plus haut encore : toute la hauteur, 80 % de la largeur.
            UvAffine uv = CameraBackgroundLayout.Compute(1920, 1080, 90, false, 1080, 2400);
            AreClose(new Vector2(0f, 0.5f), uv.Apply(new Vector2(0.5f, 1f)), "le haut de l'écran est le bord gauche de l'image");
            AreClose(new Vector2(1f, 0.5f), uv.Apply(new Vector2(0.5f, 0f)), "le bas de l'écran est le bord droit de l'image");
            AreClose(new Vector2(0.5f, 0.1f), uv.Apply(new Vector2(0f, 0.5f)), "à gauche, le bas de l'image, 10 % coupés");
            AreClose(new Vector2(0.5f, 0.9f), uv.Apply(new Vector2(1f, 0.5f)), "à droite, le haut de l'image");
        }

        [Test]
        public void HalfAndThreeQuarterTurnsAndTheMirrorAreUndone()
        {
            UvAffine half = CameraBackgroundLayout.Compute(100, 100, 180, false, 100, 100);
            AreClose(Vector2.One, half.Apply(Vector2.Zero), "demi-tour");
            UvAffine threeQuarters = CameraBackgroundLayout.Compute(100, 100, 270, false, 100, 100);
            AreClose(CameraBackgroundLayout.Compute(100, 100, -90, false, 100, 100).Apply(new Vector2(0.2f, 0.7f)), threeQuarters.Apply(new Vector2(0.2f, 0.7f)), "-90 = 270");
            AreClose(new Vector2(0f, 1f), threeQuarters.Apply(new Vector2(0f, 0f)), "trois quarts : le coin haut gauche de l'image en bas à gauche");
            UvAffine mirrored = CameraBackgroundLayout.Compute(100, 100, 0, true, 100, 100);
            AreClose(new Vector2(0.3f, 0.8f), mirrored.Apply(new Vector2(0.3f, 0.2f)), "retourné verticalement");
        }

        [Test]
        public void AWideScreenCropsTheTopAndBottom()
        {
            UvAffine uv = CameraBackgroundLayout.Compute(100, 100, 0, false, 200, 100);
            AreClose(new Vector2(0f, 0.25f), uv.Apply(Vector2.Zero), "moitié de la hauteur visible");
            AreClose(new Vector2(1f, 0.75f), uv.Apply(Vector2.One), "centrée");
        }

        static byte[] Image(int width, int height, byte gray)
        {
            var rgba = new byte[width * height * 4];
            for (int i = 0; i < rgba.Length; i++)
            {
                rgba[i] = (i % 4) == 3 ? (byte)255 : gray;
            }

            return rgba;
        }

        [Test]
        public void LuminanceIsMeasuredOnAReducedGrid()
        {
            Assert.AreEqual(1f, LuminanceMeter.Average(Image(64, 48, 255), 64, 48, 16).Value, 1e-5f);
            Assert.AreEqual(0f, LuminanceMeter.Average(Image(64, 48, 0), 64, 48, 16).Value, 1e-5f);
            byte[] green = Image(8, 8, 0);
            for (int i = 1; i < green.Length; i += 4)
            {
                green[i] = 255;
            }

            Assert.AreEqual(0.7152f, LuminanceMeter.Average(green, 8, 8, 32).Value, 1e-4f, "Rec. 709 ; grille plus grande que l'image");
            byte[] half = Image(10, 10, 0);
            for (int i = 0; i < 5 * 10 * 4; i++)
            {
                half[i] = 255;
            }

            Assert.AreEqual(0.5f, LuminanceMeter.Average(half, 10, 10, 10).Value, 1e-4f, "moitié claire");
            Assert.IsNull(LuminanceMeter.Average(new byte[10], 64, 48, 16), "image incomplète");
        }

        [Test]
        public void TheCameraIsCoveredAfterDarkSecondsBelowTheThreshold()
        {
            var gate = new CameraDarkGate(OrientationPoseTests.Settings());
            gate.Update(0.0, 0.3f);
            gate.Update(1.0, 0.02f);
            gate.Update(1.9, 0.04f);
            Assert.IsFalse(gate.IsDark, "0,9 s sous le seuil");
            gate.Update(2.0, null);
            Assert.IsFalse(gate.IsDark, "sans mesure, rien ne change");
            gate.Update(2.0, 0.01f);
            Assert.IsTrue(gate.IsDark, "1 s sous 0,05");
            gate.Update(2.1, null);
            Assert.IsTrue(gate.IsDark);
            gate.Update(2.2, 0.05f);
            Assert.IsFalse(gate.IsDark, "au seuil, la caméra voit");
            gate.Update(2.3, 0.0f);
            Assert.IsFalse(gate.IsDark, "le délai repart de zéro");
        }
    }
}
