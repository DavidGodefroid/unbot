using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Navigation;

namespace Game.Core.Robots
{
    /// <content>
    /// Déplacement sur un chemin A*. Vers un point précis (couverture, nouveau poste), un robot
    /// au sol utilise <see cref="GridPathfinder"/> ; vers sa cible, le but est la case
    /// praticable la plus proche, par le chemin, d'où la cible est à distance de combat avec
    /// une ligne dégagée (<see cref="RangePathfinder"/>), jamais la case du joueur. L'Éclaireur
    /// suit les mêmes chemins dans sa tranche de vol. Cadence des A* : un calcul par nouvelle
    /// destination, puis au plus un par <see cref="RobotSystemOptions.ReplanIntervalSeconds"/>
    /// et par robot si la destination bouge de plus d'une case ; après un échec, le délai
    /// double jusqu'à <see cref="RobotSystemOptions.MaxReplanBackoffSeconds"/> tant que la
    /// destination ne change pas de case. Tout le système lance au plus
    /// <see cref="RobotSystemOptions.MaxPathSearchesPerTick"/> recherches par pas, dans l'ordre
    /// des identifiants. Chaque pas vérifie le point d'arrivée : un robot au sol ne quitte
    /// jamais les cases marchables, un robot volant n'entre jamais dans un obstacle.
    /// </content>
    public sealed partial class RobotSystem
    {
        private GridPathfinder _pathfinder = null!;
        private RangePathfinder _rangePathfinder = null!;
        private int _pathBudget;

        /// <summary>Nombre de A* lancés pendant le dernier pas, tous robots confondus.</summary>
        public int PathSearchesLastTick { get; private set; }

        private static Vector3 Ground(Vector3 position)
        {
            return new Vector3(position.X, 0f, position.Z);
        }

        partial void OnCreated()
        {
            _pathfinder = new GridPathfinder(_options.PathMaxExploredNodes, _options.PathMaxRadiusMeters);
            _rangePathfinder = new RangePathfinder(_options.PathMaxExploredNodes, _options.PathMaxRadiusMeters);
        }

        partial void BeginTick()
        {
            _pathBudget = _options.MaxPathSearchesPerTick;
            PathSearchesLastTick = 0;
        }

        /// <summary>Prend une recherche dans le budget du pas. Faux s'il est épuisé.</summary>
        private bool TakeSearch()
        {
            if (_pathBudget <= 0)
            {
                return false;
            }

            _pathBudget--;
            PathSearchesLastTick++;
            return true;
        }

        /// <summary>Avance : le robot marche vers la case la plus proche d'où sa cible est à
        /// distance de combat, tant qu'il est trop loin ; il finit son chemin s'il n'a pas
        /// encore de ligne dégagée. Un type qui ne se repositionne pas (la Brute) repart dès
        /// qu'il perd sa ligne ; les autres attendent le contournement.</summary>
        partial void Approach(Robot robot, in RobotPlayerView target, float dt)
        {
            RobotConfig config = robot.Config;
            if (config.Flies)
            {
                FlyApproach(robot, target, dt);
                return;
            }

            if (HoldsPost(robot))
            {
                return;
            }

            float range = MaxAimDistance(config);
            bool tooFar = HorizontalDistance(robot.Position, target.CameraPosition) > range;
            bool onItsWay = robot.HasPath && !robot.PathBlocked && robot.PathIndex < robot.Path.Count;
            if (tooFar || (!robot.LineClear && (onItsWay || !config.Repositions)))
            {
                MoveAlongPath(robot, Ground(target.CameraPosition), range - (_geometry.NavCellSize * 0.5f), target.CameraPosition, dt);
            }
        }

        private bool Passable(Robot robot, Vector3 point)
        {
            return robot.Config.Flies ? !_geometry.IsOccupied(point) : _geometry.IsWalkable(point);
        }

        /// <summary>
        /// Suit le chemin vers <paramref name="goal"/> à la vitesse du type et rend vrai une fois
        /// au bout. Avec <paramref name="range"/> positif, le but est une zone : toute case d'où
        /// <paramref name="goal"/> est à cette distance, de préférence avec une ligne dégagée vers
        /// <paramref name="sightTarget"/>. Sans chemin possible, <see cref="Robot.PathBlocked"/>
        /// est levé et le robot reste sur place.
        /// </summary>
        private bool MoveAlongPath(Robot robot, Vector3 goal, float range, Vector3 sightTarget, float dt)
        {
            bool finished = robot.HasPath && !robot.PathBlocked && robot.PathIndex >= robot.Path.Count;
            bool moved = robot.HasPath && HorizontalDistance(goal, robot.PathGoal) > _geometry.NavCellSize;
            if (moved)
            {
                // La destination a changé de case : l'échec précédent ne vaut plus.
                robot.Backoff = 0f;
                robot.ReplanTimer = MathF.Min(robot.ReplanTimer, _options.ReplanIntervalSeconds);
            }

            bool stale = moved || robot.PathBlocked || (finished && range > 0f);
            if ((!robot.HasPath || (stale && robot.ReplanTimer <= 0f)) && TakeSearch())
            {
                Plan(robot, goal, range, sightTarget);
            }

            if (!robot.HasPath || robot.PathBlocked)
            {
                return false;
            }

            float left = robot.Config.SpeedMetersPerSecond * dt;
            while (left > 0f && robot.PathIndex < robot.Path.Count)
            {
                left = Step(robot, robot.Path[robot.PathIndex], left);
                if (left < 0f)
                {
                    // Un obstacle est apparu sur le chemin : nouveau calcul dès que la cadence le permet.
                    robot.PathBlocked = true;
                    return false;
                }

                if (left > 0f)
                {
                    robot.PathIndex++;
                }
            }

            if (robot.PathIndex < robot.Path.Count)
            {
                return false;
            }

            if (left <= 0f)
            {
                return false;
            }

            // Le chemin s'arrête au centre de la dernière case. Vers un point précis, le dernier pas
            // rejoint ce point. Vers une zone, la case a été jugée depuis son centre (distance, ligne
            // dégagée) : le robot le rejoint aussi quand le chemin ne quitte pas sa case de départ,
            // sans quoi il resterait à quelques centimètres d'une ligne de tir qu'il croit avoir.
            if (robot.PathRange > 0f || robot.Config.Flies)
            {
                return Step(robot, robot.Path[robot.Path.Count - 1], left) != 0f;
            }

            return Step(robot, robot.PathGoal, left) > 0f;
        }

        private void Plan(Robot robot, Vector3 goal, float range, Vector3 sightTarget)
        {
            RobotConfig config = robot.Config;
            robot.HasPath = true;
            robot.PathGoal = goal;
            robot.PathRange = range;
            robot.PathIndex = 1;
            bool found;
            bool withoutSight = false;
            if (config.Flies || range > 0f)
            {
                float sight = range > 0f ? (config.Flies ? robot.CruiseHeight : 0f) + RobotBody.MuzzleOffset(config) : -1f;
                found = _rangePathfinder.FindPath(
                    _geometry, robot.Position, goal, range, config.Flies ? robot.CruiseHeight : (float?)null, sight, sightTarget, robot.Path);
                withoutSight = _rangePathfinder.LastWithoutSight;
            }
            else
            {
                found = _pathfinder.FindPath(_geometry, robot.Position, goal, robot.Path);
            }

            robot.PathBlocked = !found;
            robot.PathWithoutSight = found && withoutSight;
            if (found && !withoutSight)
            {
                robot.Backoff = 0f;
                robot.ReplanTimer = _options.ReplanIntervalSeconds;
                return;
            }

            if (!found && config.FlightHeightMeters is FloatRange height)
            {
                // Pas de passage à cette hauteur : l'Éclaireur essaie le milieu, le haut puis le bas de sa
                // tranche, une recherche par pas, avant de patienter.
                robot.HeightTries++;
                robot.CruiseHeight = height.Min + ((height.Max - height.Min) * 0.5f * (robot.HeightTries % 3));
                if (robot.HeightTries % 3 != 0)
                {
                    robot.ReplanTimer = 0f;
                    return;
                }
            }

            // Échec, ou aucune case avec une ligne dégagée : délai croissant avant de recommencer.
            robot.Backoff = Math.Clamp(robot.Backoff * 2f, _options.ReplanIntervalSeconds, _options.MaxReplanBackoffSeconds);
            robot.ReplanTimer = robot.Backoff;
        }

        /// <summary>Avance vers <paramref name="point"/> d'au plus <paramref name="reach"/> mètres.
        /// Rend la distance qui reste à parcourir (positive si le point est atteint), ou une
        /// valeur négative si le pas finirait hors des cases marchables ou dans un obstacle.</summary>
        private float Step(Robot robot, Vector3 point, float reach)
        {
            Vector3 position = robot.Position;
            if (robot.Config.Flies)
            {
                // L'Éclaireur rejoint d'abord sa hauteur de croisière, à la verticale, puis avance à plat.
                float climb = robot.CruiseHeight - position.Y;
                if (MathF.Abs(climb) > TimeEpsilon)
                {
                    float vertical = MathF.Min(MathF.Abs(climb), reach);
                    position.Y += MathF.Sign(climb) * vertical;
                    reach -= vertical;
                    if (_geometry.IsOccupied(position))
                    {
                        return -1f;
                    }

                    robot.Position = position;
                    if (reach <= 0f)
                    {
                        return 0f;
                    }
                }

                point.Y = position.Y;
            }

            Vector3 delta = point - position;
            float length = delta.Length();
            Vector3 next = length < reach ? point : position + (delta * (reach / length));
            if (!Passable(robot, next))
            {
                return -1f;
            }

            Face(robot, point);
            robot.Position = next;
            return length < reach ? reach - length : 0f;
        }

        partial void FlyApproach(Robot robot, in RobotPlayerView target, float dt);
    }
}
