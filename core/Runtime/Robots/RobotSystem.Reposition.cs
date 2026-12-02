using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;

namespace Game.Core.Robots
{
    /// <content>
    /// Repositionnement et contournement (annexe B). Les postes candidats sont pris sur un
    /// cercle centré sur la cible : le robot garde sa distance de combat et se décale le long
    /// du cercle. Le Tireur d'élite, lui, prend le plus grand cercle disponible.
    /// </content>
    public sealed partial class RobotSystem
    {
        private const int FlankPending = 0;
        private const int FlankFound = 1;
        private const int FlankNone = -1;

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
            RobotConfig config = robot.Config;
            if (robot.FlankStage > 0 || Elapsed(robot.NoLineSeconds, _config.FlankAfterSeconds))
            {
                int flank = ChooseFlankPoint(robot, target);
                if (flank == FlankPending)
                {
                    // Le budget d'A* du pas est épuisé : la suite au pas suivant.
                    done = false;
                    return;
                }

                robot.NoLineSeconds = 0f;
                robot.Flanking = flank == FlankFound;
                if (robot.Flanking)
                {
                    robot.DestinationChosen = true;
                    robot.HasPath = false;
                    robot.ShotsAtPost = 0;
                }
            }

            if (config.Flies && !robot.Flanking)
            {
                FlyReposition(robot, target, dt, ref done);
                return;
            }

            if (!robot.DestinationChosen)
            {
                if (HoldsPost(robot))
                {
                    return;
                }

                robot.DestinationChosen = true;
                robot.ShotsAtPost = 0;
                if (!ChooseNewPost(robot, target))
                {
                    return;
                }
            }

            // Arrivé, ou sans chemin possible : le robot repart en Avance d'où il est.
            done = MoveAlongPath(robot, robot.Destination, 0f, default, dt) || robot.PathBlocked;
        }

        /// <summary>
        /// Avant son premier tir, le Tireur d'élite rejoint la plus grande distance disponible :
        /// le plus grand cercle (dans la limite d'engagement) qui a un point praticable avec une
        /// ligne dégagée et un chemin pour y aller. Tant qu'il s'y rend, il ne cherche ni
        /// couverture ni jeton. Sans cercle plus lointain atteignable, il reste où il est.
        /// </summary>
        partial void SeekFarPost(Robot robot, in RobotPlayerView target, float dt, ref bool busy)
        {
            if (!robot.NeedsPost)
            {
                return;
            }

            busy = true;
            if (!robot.DestinationChosen)
            {
                if (!ChooseFarPost(robot, target))
                {
                    busy = false;
                    robot.NeedsPost = false;
                    return;
                }

                robot.DestinationChosen = true;
                robot.HasPath = false;
                robot.Backoff = 0f;
            }

            if (MoveAlongPath(robot, robot.Destination, 0f, default, dt))
            {
                robot.NeedsPost = false;
                robot.DestinationChosen = false;
            }
            else if (robot.PathBlocked)
            {
                // Pas de chemin vers ce cercle : le suivant, plus petit.
                robot.PostAttempt++;
                robot.DestinationChosen = false;
            }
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

        /// <summary>Rayon du cercle numéro <paramref name="attempt"/> du Tireur d'élite : du plus
        /// grand, une case en deçà de la limite pour rester à portée, au plus petit.</summary>
        private float FarCircle(RobotConfig config, int attempt)
        {
            int samples = _options.RepositionSamples;
            return (MaxAimDistance(config) - _geometry.NavCellSize) * (samples - attempt) / samples;
        }

        /// <summary>Point d'un cercle, décalé de <paramref name="angle"/> par rapport au robot, à la
        /// hauteur du robot ; vrai s'il est praticable.</summary>
        private bool PostPoint(Robot robot, Vector3 center, Vector3 direction, float radius, float angle, out Vector3 point)
        {
            point = center + (RotateAroundY(direction, angle) * radius);
            point.Y = robot.Config.Flies ? robot.CruiseHeight : 0f;
            return Passable(robot, point);
        }

        private bool ChooseFarPost(Robot robot, in RobotPlayerView target)
        {
            Vector3 center = Ground(target.CameraPosition);
            Vector3 muzzle = robot.Muzzle - robot.Position;
            float current = PostCircle(robot, center, out Vector3 direction);
            bool tooFar = HorizontalDistance(robot.Position, center) > MaxAimDistance(robot.Config);
            for (; robot.PostAttempt < _options.RepositionSamples; robot.PostAttempt++)
            {
                float radius = FarCircle(robot.Config, robot.PostAttempt);
                if (!tooFar && radius <= current)
                {
                    break;
                }

                // Droit derrière lui d'abord, puis de part et d'autre par pas de reposition.min_distance_m.
                float step = ChordAngle(_config.RepositionMinDistanceMeters, radius);
                for (int n = 0; n <= 4; n++)
                {
                    for (int side = 1; side >= (n == 0 ? 1 : -1); side -= 2)
                    {
                        if (PostPoint(robot, center, direction, radius, side * n * step, out Vector3 point)
                            && _geometry.IsLineClear(point + muzzle, target.CameraPosition))
                        {
                            robot.Destination = point;
                            return true;
                        }
                    }
                }
            }

            return false;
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
            bool found = false;
            for (int n = 0; n < _options.RepositionSamples; n++)
            {
                float chord = _config.RepositionMinDistanceMeters * (1f + _random.NextFloat());
                float sign = (_random.NextUInt() & 1u) == 0u ? 1f : -1f;
                if (config.PrefersFarthest)
                {
                    radius = FarCircle(config, n);
                }

                if (!PostPoint(robot, center, direction, radius, sign * ChordAngle(chord, radius), out Vector3 point)
                    || HorizontalDistance(point, old) < _config.RepositionMinDistanceMeters)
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
        /// dégagée. Le côté le plus court est celui dont le chemin A* est le plus court ; à
        /// égalité, le gauche. Si aucun des deux côtés ne donne de point atteignable, le robot
        /// prend la case la plus proche d'où il voit sa cible (<see cref="NearestSightCell"/>) :
        /// tant qu'une telle case existe, un robot sans ligne finit toujours par bouger. Les A*
        /// sont pris dans le budget du pas : s'il est épuisé, la méthode rend
        /// <see cref="FlankPending"/> et reprend au pas suivant.
        /// </summary>
        private int ChooseFlankPoint(Robot robot, in RobotPlayerView target)
        {
            Vector3 center = Ground(target.CameraPosition);
            Vector3 muzzle = robot.Muzzle - robot.Position;
            float radius = PostCircle(robot, center, out Vector3 direction);
            float step = ChordAngle(_config.RepositionMinDistanceMeters, radius);
            for (; robot.FlankStage < 2; robot.FlankStage++)
            {
                int side = robot.FlankStage == 0 ? 1 : -1;
                for (int n = 1; n * step <= MathF.PI; n++)
                {
                    if (!PostPoint(robot, center, direction, radius, side * n * step, out Vector3 point)
                        || !_geometry.IsLineClear(point + muzzle, target.CameraPosition))
                    {
                        continue;
                    }

                    if (!TakeSearch())
                    {
                        return FlankPending;
                    }

                    float length = PathLength(robot, point);
                    if (length < robot.FlankLength)
                    {
                        robot.FlankLength = length;
                        robot.Destination = point;
                    }

                    break;
                }
            }

            bool found = robot.FlankLength < float.PositiveInfinity;
            if (!found)
            {
                // Aucun point du cercle ne convient (petite pièce : le cercle sort des murs) ou aucun
                // n'est atteignable : le contournement vise alors la case la plus proche, par le chemin.
                if (!TakeSearch())
                {
                    return FlankPending;
                }

                found = NearestSightCell(robot, target, out Vector3 cell);
                robot.Destination = found ? cell : robot.Destination;
            }

            robot.FlankStage = 0;
            robot.FlankLength = float.PositiveInfinity;
            return found ? FlankFound : FlankNone;
        }

        /// <summary>
        /// Case praticable la plus proche du robot, par le chemin, d'où sa cible est à distance de
        /// tir avec une ligne dégagée depuis le canon. Faux s'il n'y en a aucune d'atteignable : la
        /// cible n'est alors visible de nulle part, et le robot attend sur place.
        /// </summary>
        private bool NearestSightCell(Robot robot, in RobotPlayerView target, out Vector3 cell)
        {
            RobotConfig config = robot.Config;
            float height = config.Flies ? robot.CruiseHeight : 0f;
            float range = MaxAimDistance(config) - (_geometry.NavCellSize * 0.5f);
            bool found = _rangePathfinder.FindPath(
                _geometry,
                robot.Position,
                Ground(target.CameraPosition),
                range,
                config.Flies ? height : (float?)null,
                height + (robot.Muzzle.Y - robot.Position.Y),
                target.CameraPosition,
                _flankPath);
            if (!found || _rangePathfinder.LastWithoutSight)
            {
                cell = default;
                return false;
            }

            cell = _flankPath[_flankPath.Count - 1];
            cell.Y = height;
            return true;
        }

        private float PathLength(Robot robot, Vector3 to)
        {
            bool found = robot.Config.Flies
                ? _rangePathfinder.FindPath(_geometry, robot.Position, to, 0f, robot.CruiseHeight, -1f, default, _flankPath)
                : _pathfinder.FindPath(_geometry, robot.Position, to, _flankPath);
            if (!found)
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
