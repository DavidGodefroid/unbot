using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;

namespace Game.Core.Robots
{
    /// <content>
    /// Repositionnement au sol (annexe B). Les postes candidats sont pris sur un cercle centré
    /// sur la cible : le robot garde sa distance de combat et se décale le long du cercle.
    /// </content>
    public sealed partial class RobotSystem
    {
        private readonly List<Vector3> _flankPath = new List<Vector3>();

        private static Vector3 RotateAroundY(Vector3 v, float angle)
        {
            float cos = MathF.Cos(angle);
            float sin = MathF.Sin(angle);
            return new Vector3((v.X * cos) + (v.Z * sin), 0f, (v.Z * cos) - (v.X * sin));
        }

        /// <summary>Angle au centre d'une corde de <paramref name="chord"/> mètres sur un cercle de ce rayon.</summary>
        private static float ChordAngle(float chord, float radius)
        {
            return 2f * MathF.Asin(MathF.Min(1f, chord / (2f * radius)));
        }

        partial void RepositionStep(Robot robot, in RobotPlayerView target, float dt, ref bool done)
        {
            if (robot.Config.Flies)
            {
                FlyReposition(robot, target, dt, ref done);
                return;
            }

            bool flank = Elapsed(robot.NoLineSeconds, _config.FlankAfterSeconds);
            if (!robot.DestinationChosen || flank)
            {
                if (!flank && HoldsPost(robot))
                {
                    return;
                }

                robot.DestinationChosen = true;
                robot.HasPath = false;
                robot.NoLineSeconds = 0f;
                robot.ShotsAtPost = 0;
                if (!(flank ? ChooseFlankPoint(robot, target) : ChooseNewPost(robot, target)))
                {
                    return;
                }
            }

            // Arrivé, ou sans chemin possible : le robot repart en Avance d'où il est.
            done = MoveAlongPath(robot, robot.Destination, dt) || robot.PathBlocked;
        }

        /// <summary>Direction de la cible vers le robot et rayon du cercle des postes.</summary>
        private float PostCircle(Robot robot, Vector3 center, out Vector3 direction)
        {
            Vector3 offset = Ground(robot.Position - center);
            float distance = offset.Length();
            direction = distance > 1e-3f ? offset / distance : Vector3.UnitZ;
            float radius = Math.Clamp(distance, robot.Config.CombatDistanceMeters.Min, MaxAimDistance(robot.Config));
            return MathF.Max(radius, _geometry.NavCellSize);
        }

        /// <summary>
        /// Nouveau poste à <c>reposition.min_distance_m</c> au moins de l'ancien : une corde
        /// tirée entre une et deux fois cette distance, d'un côté tiré au hasard, sur le cercle
        /// de la distance actuelle (du plus grand cercle au plus petit pour le Tireur d'élite,
        /// qui préfère la plus grande distance disponible). Le premier point praticable avec une
        /// ligne dégagée l'emporte ; à défaut, le premier praticable.
        /// </summary>
        private bool ChooseNewPost(Robot robot, in RobotPlayerView target)
        {
            RobotConfig config = robot.Config;
            Vector3 center = Ground(target.CameraPosition);
            Vector3 old = robot.HasPost ? robot.Post : robot.Position;
            Vector3 muzzle = robot.Muzzle - robot.Position;
            float radius = PostCircle(robot, center, out Vector3 direction);
            float max = MaxAimDistance(config);
            int samples = _options.RepositionSamples;
            bool found = false;
            for (int n = 0; n < samples; n++)
            {
                float chord = _config.RepositionMinDistanceMeters * (1f + _random.NextFloat());
                float sign = (_random.NextUInt() & 1u) == 0u ? 1f : -1f;
                if (config.PrefersFarthest)
                {
                    radius = max * (samples - n) / samples;
                }

                Vector3 point = center + (RotateAroundY(direction, sign * ChordAngle(chord, radius)) * radius);
                if (!_geometry.IsWalkable(point) || HorizontalDistance(point, old) < _config.RepositionMinDistanceMeters)
                {
                    continue;
                }

                if (_geometry.IsLineClear(point + muzzle, target.CameraPosition))
                {
                    robot.Destination = point;
                    return true;
                }

                if (!found)
                {
                    found = true;
                    robot.Destination = point;
                }
            }

            return found;
        }

        /// <summary>
        /// Contournement : de chaque côté, le robot longe le cercle par pas de
        /// <c>reposition.min_distance_m</c> jusqu'au premier point praticable d'où la ligne est
        /// dégagée. Le côté le plus court est celui dont le chemin A* est le plus court (deux
        /// A* hors budget, au plus une fois par <c>flank_after_s</c> et par robot) ; à égalité,
        /// le gauche.
        /// </summary>
        private bool ChooseFlankPoint(Robot robot, in RobotPlayerView target)
        {
            Vector3 center = Ground(target.CameraPosition);
            Vector3 muzzle = robot.Muzzle - robot.Position;
            float radius = PostCircle(robot, center, out Vector3 direction);
            float step = ChordAngle(_config.RepositionMinDistanceMeters, radius);
            float shortest = float.PositiveInfinity;
            for (int side = 1; side >= -1; side -= 2)
            {
                for (int n = 1; n * step <= MathF.PI; n++)
                {
                    Vector3 point = center + (RotateAroundY(direction, side * n * step) * radius);
                    if (_geometry.IsWalkable(point) && _geometry.IsLineClear(point + muzzle, target.CameraPosition))
                    {
                        float length = PathLength(robot.Position, point);
                        if (length < shortest)
                        {
                            shortest = length;
                            robot.Destination = point;
                        }

                        break;
                    }
                }
            }

            return shortest < float.PositiveInfinity;
        }

        private float PathLength(Vector3 from, Vector3 to)
        {
            if (!_pathfinder.FindPath(_geometry, from, to, _flankPath))
            {
                return float.PositiveInfinity;
            }

            float length = 0f;
            for (int n = 1; n < _flankPath.Count; n++)
            {
                length += Vector3.Distance(_flankPath[n - 1], _flankPath[n]);
            }

            return length;
        }

        partial void FlyReposition(Robot robot, in RobotPlayerView target, float dt, ref bool done);
    }
}
