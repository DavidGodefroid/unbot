using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>Section 7 : « laser et barre de vie lisibles pour les daltoniens ». Chaque paire qui
    /// porte une information se distingue par la luminance (contraste WCAG 2.x), en vision normale et
    /// sous simulation de la protanopie, de la deutéranopie et de la tritanopie (Machado, Oliveira et
    /// Fernandes, 2009, sévérité 1, en RGB linéaire) ; la luminance vaut aussi pour l'achromatopsie.</summary>
    public sealed class ColorVisionTests
    {
        public enum Vision
        {
            Normal,
            Protanopia,
            Deuteranopia,
            Tritanopia,
        }

        private static readonly Rgba White = new Rgba(1f, 1f, 1f);
        private static readonly Rgba Black = new Rgba(0f, 0f, 0f);
        private static readonly Rgba Grey = new Rgba(0.5f, 0.5f, 0.5f);
        private static readonly Rgba LightGrey = new Rgba(0.8f, 0.8f, 0.8f);

        /// <summary>Fonds de caméra testés : blanc, clair, gris moyen, noir, et le métal des robots.</summary>
        private static readonly Rgba[] Backgrounds = { White, LightGrey, Grey, Black, HudPalette.RobotMetal };

        /// <summary>Un signe fait de couches opaques (remplissage, puis contours vers l'extérieur) se
        /// voit sur chaque fond si l'une d'elles y atteint 3:1 (WCAG 1.4.11), et chaque couche se
        /// détache de la précédente.</summary>
        private static void AssertVisibleWithOutline(Vision vision, string what, params Rgba[] layers)
        {
            for (int n = 1; n < layers.Length; n++)
            {
                Assert.That(Contrast(layers[n - 1], layers[n], vision), Is.GreaterThanOrEqualTo(3.0), $"{what} : couche {n}");
            }

            foreach (Rgba background in Backgrounds)
            {
                double best = 0.0;
                foreach (Rgba layer in layers)
                {
                    best = Math.Max(best, Contrast(layer, background, vision));
                }

                Assert.That(best, Is.GreaterThanOrEqualTo(3.0), $"{what} sur ({background.R} ; {background.G} ; {background.B})");
            }
        }

        [Test]
        public void White_text_on_a_panel_stays_readable_over_a_white_camera_image([Values] Vision vision)
        {
            foreach (Rgba camera in Backgrounds)
            {
                // Pire cas : mélange en espace linéaire (l'espace de mélange de UI Toolkit n'est pas vérifié ici).
                Assert.That(Contrast(HudPalette.Text, OverLinear(HudPalette.Panel, camera), vision), Is.GreaterThanOrEqualTo(4.5), "WCAG AA, texte normal");
            }

            Assert.That(Contrast(HudPalette.TextOnAccent, HudPalette.Accent, vision), Is.GreaterThanOrEqualTo(4.5), "libellé du bouton de tir");
        }

        [Test]
        public void The_health_bar_fill_stands_out_from_its_track([Values] Vision vision)
        {
            foreach (Rgba camera in Backgrounds)
            {
                Assert.That(Contrast(HudPalette.HealthFill, OverLinear(HudPalette.Panel, camera), vision), Is.GreaterThanOrEqualTo(3.0), "composant graphique, WCAG 1.4.11");
            }
        }

        [Test]
        public void The_robot_laser_stands_out_from_the_robot_and_keeps_its_contrast_for_colour_blind_players([Values] Vision vision)
        {
            Assert.That(Contrast(HudPalette.Laser, HudPalette.RobotMetal, vision), Is.GreaterThanOrEqualTo(3.0));
            foreach (Rgba background in new[] { HudPalette.RobotMetal, Grey, Black })
            {
                double normal = Contrast(HudPalette.Laser, background, Vision.Normal);
                Assert.That(Contrast(HudPalette.Laser, background, vision), Is.GreaterThanOrEqualTo(0.85 * normal), "la dichromasie ne fait pas disparaître le laser");
            }
        }

        [Test]
        public void The_laser_keeps_a_dark_halo_that_shows_on_light_backgrounds([Values] Vision vision)
        {
            // Relecture de la PR #445 : jaune sur fond clair, 1,3 à 1,5:1 seulement.
            AssertVisibleWithOutline(vision, "laser", HudPalette.Laser, HudPalette.LaserHalo);
            Assert.That(HudPalette.LaserHaloWidthScale, Is.GreaterThanOrEqualTo(2f), "le halo déborde du laser des deux côtés");
        }

        [Test]
        public void Arrows_and_the_in_frame_mark_keep_a_contrasting_outline_on_every_background([Values] Vision vision)
        {
            // Relecture de la PR #445 : flèche rouge sur gris moyen, 1,04:1 sans contour.
            AssertVisibleWithOutline(vision, "flèche et marque de visée", HudPalette.AimArrow, HudPalette.AimArrowInnerOutline, HudPalette.ArrowOutline);
            AssertVisibleWithOutline(vision, "flèche de dégât", HudPalette.Text, HudPalette.ArrowOutline);
            Assert.AreEqual(1f, HudPalette.ArrowOutline.A, "contour opaque");
            Assert.AreEqual(1f, HudPalette.AimArrowInnerOutline.A, "liseré opaque");
            Assert.That(HudPalette.ArrowOutlineWidth, Is.GreaterThanOrEqualTo(2f));
        }

        [Test]
        public void Aiming_and_damage_arrows_differ_by_more_than_their_hue([Values] Vision vision)
        {
            Assert.That(Contrast(HudPalette.AimArrow, HudPalette.Text, vision), Is.GreaterThanOrEqualTo(3.0));
            Assert.That(Contrast(HudPalette.AimArrow, new Rgba(0f, 0f, 0f), vision), Is.GreaterThanOrEqualTo(3.0), "visible sur une scène sombre");
        }

        [Test]
        public void The_laser_colour_is_the_one_of_the_laser_material()
        {
            string material = File.ReadAllText(Path.Combine(Path.GetDirectoryName(ThisFile()), "..", "..", "..", "Materials", "RobotLaser.mat"));
            Match m = Regex.Match(material, @"_BaseColor: \{r: ([0-9.]+), g: ([0-9.]+), b: ([0-9.]+)");
            Assert.IsTrue(m.Success);
            // Comparaison numérique, indépendante de la culture (une chaîne formatée en fr-FR porte une virgule).
            Assert.AreEqual(HudPalette.Laser.R, float.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 1e-4f);
            Assert.AreEqual(HudPalette.Laser.G, float.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), 1e-4f);
            Assert.AreEqual(HudPalette.Laser.B, float.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), 1e-4f);
        }

        [Test]
        public void The_simulation_matches_known_values()
        {
            // Un rouge pur perd près de la moitié de sa luminance pour un protanope (0,114 contre 0,213).
            Assert.AreEqual(0.114, Luminance(new Rgba(1f, 0f, 0f), Vision.Protanopia), 0.002);
            Assert.AreEqual(0.2126, Luminance(new Rgba(1f, 0f, 0f), Vision.Normal), 1e-6);
            Assert.AreEqual(21.0, Contrast(White, Black, Vision.Normal), 1e-6);
            foreach (Vision vision in Enum.GetValues(typeof(Vision)))
            {
                Assert.AreEqual(1.0, Luminance(White, vision), 0.02, "le blanc reste blanc : " + vision);
            }
        }

        /// <summary>Rapport de contraste WCAG entre deux couleurs opaques.</summary>
        public static double Contrast(Rgba a, Rgba b, Vision vision)
        {
            (double la, double lb) = (Luminance(a, vision), Luminance(b, vision));
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary>Luminance relative (WCAG), après simulation de la vision.</summary>
        public static double Luminance(Rgba c, Vision vision)
        {
            double r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
            double[] m = Matrix(vision);
            if (m != null)
            {
                (r, g, b) = (Clamp((m[0] * r) + (m[1] * g) + (m[2] * b)), Clamp((m[3] * r) + (m[4] * g) + (m[5] * b)), Clamp((m[6] * r) + (m[7] * g) + (m[8] * b)));
            }

            return (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
        }

        /// <summary>Couleur translucide posée sur un fond opaque, mélange en RGB linéaire.</summary>
        public static Rgba OverLinear(Rgba top, Rgba bottom)
        {
            float Mix(float t, float u) => (float)Gamma((top.A * Linear(t)) + ((1f - top.A) * Linear(u)));
            return new Rgba(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
        }

        private static double[] Matrix(Vision vision) => vision switch
        {
            Vision.Protanopia => new[] { 0.152286, 1.052583, -0.204868, 0.114503, 0.786281, 0.099216, -0.003882, -0.048116, 1.051998 },
            Vision.Deuteranopia => new[] { 0.367322, 0.860646, -0.227968, 0.280085, 0.672501, 0.047413, -0.011820, 0.042940, 0.968881 },
            Vision.Tritanopia => new[] { 1.255528, -0.076749, -0.178779, -0.078411, 0.930809, 0.147602, 0.004733, 0.691367, 0.303900 },
            _ => null,
        };

        private static double Clamp(double v) => Math.Min(1.0, Math.Max(0.0, v));

        private static double Linear(float v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

        private static double Gamma(double v) => v <= 0.0031308 ? v * 12.92 : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055;

        private static string ThisFile([CallerFilePath] string path = "") => path;
    }
}
