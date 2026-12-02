using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>
    /// Le point faible n'est jamais caché par le robot lui-même : vu de tout le tour (24 lacets),
    /// à 3 et 6 m, par un joueur debout (yeux à 1,6 m) ou baissé (1,3 m), et pour l'Éclaireur à ses
    /// deux hauteurs de vol extrêmes, une part suffisante de la gemme se voit. Plus bas (joueur
    /// accroupi, 1,1 m) et juste devant le Tireur d'élite, son propre canon, braqué sur le joueur,
    /// passe devant la gemme (4 rayons sur 13 mesurés) : c'est le canon, pas la carrosserie.
    /// </summary>
    /// <remarks>
    /// Mesure : 13 rayons visent le disque apparent de la gemme (centre, 4 points à un quart du rayon,
    /// 8 à la moitié, tous dans la silhouette de l'octaèdre) ; on compte ceux dont le premier volume
    /// touché est la gemme. Seuil : <see cref="MinVisible"/> = 5 sur 13 sous CHAQUE angle, soit au
    /// moins un disque de la moitié du rayon environ dégagé : à 6 m, sur un écran de 1080 px qui couvre
    /// 50°, une tache de 6 px au moins pour le Tireur d'élite (rayon 10 cm), assez pour viser, alors
    /// que la balle du joueur doit de toute façon passer par ce trou pour toucher la sphère.
    /// </remarks>
    public sealed class WeakPointVisibilityTests
    {
        public const int MinVisible = 5;

        /// <summary>Rayons qui atteignent la gemme depuis <paramref name="eye"/> (repère de la base du corps), sur 13.</summary>
        public static int Visible(RobotModel model, Vector3 eye)
        {
            Vector3 core = model.WeakPoint, view = Vector3.Normalize(core - eye);
            Vector3 u = Vector3.Normalize(Vector3.Cross(view, MathF.Abs(view.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            Vector3 v = Vector3.Cross(view, u);
            float r = model.Config.WeakPointRadiusMeters;
            var targets = new List<Vector3> { core };
            for (int k = 0; k < 8; k++)
            {
                float a = k * MathF.PI / 4f;
                Vector3 radial = (MathF.Cos(a) * u) + (MathF.Sin(a) * v);
                targets.Add(core + (0.5f * r * radial));
                if (k % 2 == 1)
                {
                    targets.Add(core + (0.25f * r * radial));
                }
            }

            // Le rayon va au-delà du centre : il traverse la gemme et touche sa face avant.
            return targets.Count(t => ModelRaycast.FirstHit(model, eye, t + (view * r))?.Role == PartRole.WeakPoint);
        }

        /// <summary>Yeux du joueur, repère de la base du corps du robot.</summary>
        public static IEnumerable<(string Name, Vector3 Eye)> Eyes(RobotModel model)
        {
            float[] bases = model.Config.Flies ? new[] { model.Config.FlightHeightMeters.Min - (model.Config.BodyHeightMeters / 2f), model.Config.FlightHeightMeters.Max - (model.Config.BodyHeightMeters / 2f) } : new[] { 0f };
            foreach (float b in bases)
            {
                foreach (float eyeHeight in new[] { 1.6f, 1.3f })
                {
                    foreach (float distance in new[] { 3f, 6f })
                    {
                        for (int k = 0; k < 24; k++)
                        {
                            float yaw = k * MathF.PI / 12f;
                            Vector3 eye = new Vector3(MathF.Sin(yaw) * distance, eyeHeight - b, MathF.Cos(yaw) * distance);
                            yield return ($"base à {b:0.0} m, yeux à {eyeHeight} m, {distance} m, {k * 15}°", eye);
                        }
                    }
                }
            }
        }

        [TestCaseSource(typeof(RobotModelsTests), nameof(RobotModelsTests.Types))]
        public void The_weak_point_shows_from_every_side_and_from_the_player_eye_height(RobotType type)
        {
            RobotModel model = RobotModelsTests.Model(type);
            var worst = (Name: string.Empty, Count: int.MaxValue);
            foreach (var (name, eye) in Eyes(model))
            {
                int seen = Visible(model, eye);
                worst = seen < worst.Count ? (name, seen) : worst;
            }

            TestContext.WriteLine($"{type} : pire vue {worst.Name}, {worst.Count} rayons sur 13");
            Assert.GreaterOrEqual(worst.Count, MinVisible, $"{type} : {worst.Name}");
        }
    }
}
