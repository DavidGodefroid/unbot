using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;

namespace Game.Core.Testing
{
    /// <content>Décision de déplacement : se cacher, ramasser, revenir tirer.</content>
    public sealed partial class SimulatedPlayer
    {
        /// <summary>Pas entre deux recherches de couverture ou de chemin restées sans résultat.</summary>
        private const int RetrySteps = 15;

        private readonly List<uint> _threatIds = new List<uint>();
        private readonly List<CoverCandidate> _candidates = new List<CoverCandidate>();
        private bool _hiding;
        private bool _hasPost;
        private Vector3 _post;
        private int _retryIn;

        /// <summary>Vrai tant qu'il se cache d'un robot qui le vise.</summary>
        public bool IsHiding => _hiding;

        partial void OnIdle() => _hiding = false;

        partial void Remember(uint robotId)
        {
            if (!_threatIds.Contains(robotId))
            {
                _threatIds.Add(robotId);
            }
        }

        partial void Decide(bool threatened, bool seesTarget)
        {
            _retryIn = Math.Max(0, _retryIn - 1);
            float standing = _options.StandingEyeHeightMeters;
            if (threatened)
            {
                bool plan = _retryIn == 0 && Arrived();
                if (!_hiding)
                {
                    // Le poste de tir : là où il reviendra une fois la menace passée.
                    _hiding = true;
                    _hasPost = true;
                    _post = CellCenter(_pose.Position, 0, 0);
                    plan = true;
                }

                if (plan)
                {
                    _retryIn = RetrySteps;
                    if (!PlanCover())
                    {
                        Stay();
                    }
                }

                return;
            }

            if (_hiding)
            {
                if (ThreatStillAiming())
                {
                    return;
                }

                _hiding = false;
                _threatIds.Clear();
            }

            bool moving;
            if (FindUsefulPickup(out Vector3 pickup))
            {
                moving = TryGoTo(pickup, standing);
            }
            else if (!seesTarget && _hasPost && _simulation.EncounterPhase == EncounterPhase.Active)
            {
                moving = TryGoTo(_post, standing);
            }
            else
            {
                moving = false;
            }

            if (!moving)
            {
                Stay();
                _goalHeight = standing;
            }
        }

        private bool TryGoTo(Vector3 point, float height)
        {
            if (_hasGoal || _retryIn == 0)
            {
                if (GoTo(point, height))
                {
                    return true;
                }

                _retryIn = RetrySteps;
            }

            return false;
        }

        private bool ThreatStillAiming()
        {
            IReadOnlyList<Robot> robots = _simulation.Robots;
            for (int i = 0; i < robots.Count; i++)
            {
                bool aiming = robots[i].State == RobotState.Aiming || robots[i].State == RobotState.Firing;
                if (aiming && _threatIds.Contains(robots[i].Id))
                {
                    return true;
                }
            }

            return false;
        }

        private Vector3 CellCenter(Vector3 position, int di, int dj)
        {
            float cell = _geometry.NavCellSize;
            return new Vector3(
                (MathF.Floor(position.X / cell) + di + 0.5f) * cell,
                0f,
                (MathF.Floor(position.Z / cell) + dj + 0.5f) * cell);
        }

        /// <summary>Vrai si aucun robot en Visée ou en Tir n'a de ligne dégagée vers ce point.</summary>
        private bool IsHidden(Vector3 eye)
        {
            IReadOnlyList<Robot> robots = _simulation.Robots;
            for (int i = 0; i < robots.Count; i++)
            {
                bool aiming = robots[i].State == RobotState.Aiming || robots[i].State == RobotState.Firing;
                if (aiming && _geometry.IsLineClear(robots[i].Muzzle, eye))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Cherche, une case sur deux autour du joueur, le point caché le plus vite atteint,
        /// debout ou accroupi, et en fait le but. Rend faux s'il n'y en a pas d'accessible.</summary>
        private bool PlanCover()
        {
            Vector3 eye = _pose.Position;
            int reach = (int)MathF.Ceiling(_options.CoverSearchRadiusMeters / _geometry.NavCellSize);
            _candidates.Clear();
            for (int dj = -reach; dj <= reach; dj += 2)
            {
                for (int di = -reach; di <= reach; di += 2)
                {
                    Vector3 point = CellCenter(eye, di, dj);
                    if (!_geometry.IsWalkable(point))
                    {
                        continue;
                    }

                    float walk = Vector3.Distance(point, new Vector3(eye.X, 0f, eye.Z)) / _options.WalkSpeedMetersPerSecond;
                    AddCandidate(point, _options.StandingEyeHeightMeters, walk, eye.Y);
                    AddCandidate(point, _options.CrouchedEyeHeightMeters, walk, eye.Y);
                }
            }

            _candidates.Sort(CoverCandidate.Compare);
            for (int i = 0; i < _candidates.Count && i < 3; i++)
            {
                if (GoTo(_candidates[i].Point, _candidates[i].Height))
                {
                    return true;
                }
            }

            return false;
        }

        private void AddCandidate(Vector3 point, float height, float walkSeconds, float currentHeight)
        {
            if (IsHidden(new Vector3(point.X, height, point.Z)))
            {
                float seconds = MathF.Max(walkSeconds, MathF.Abs(height - currentHeight) / _options.StanceSpeedMetersPerSecond);
                _candidates.Add(new CoverCandidate(point, height, seconds, _candidates.Count));
            }
        }

        private readonly struct CoverCandidate
        {
            public CoverCandidate(Vector3 point, float height, float seconds, int order)
            {
                Point = point;
                Height = height;
                Seconds = seconds;
                Order = order;
            }

            public Vector3 Point { get; }

            public float Height { get; }

            public float Seconds { get; }

            public int Order { get; }

            public static int Compare(CoverCandidate a, CoverCandidate b)
            {
                int bySeconds = a.Seconds.CompareTo(b.Seconds);
                return bySeconds != 0 ? bySeconds : a.Order.CompareTo(b.Order);
            }
        }
    }
}
