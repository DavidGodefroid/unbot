using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Combat
{
    /// <summary>
    /// Résolution d'un tir instantané du joueur (docs/spec.md, section 2, « Visée et tir ») : le
    /// rayon s'arrête au premier obstacle, robot ou géométrie réelle.
    /// </summary>
    public static class ShotResolver
    {
        /// <summary>
        /// Lance le rayon depuis <paramref name="origin"/> (la caméra) et rend le premier obstacle.
        /// Un robot est touché si le rayon atteint son corps ou son point faible avant la géométrie
        /// réelle ; le plus proche l'emporte, et à distance égale le premier de la liste. Le point
        /// faible compte dès que le rayon traverse sa sphère, même enfouie dans le corps : le corps
        /// d'un robot ne protège pas son propre point faible, et un corps atteint avant la limite du
        /// rayon (mur ou portée) donne le point faible même si la sphère commence juste après. La
        /// distance retenue pour les dégâts est celle de l'entrée du rayon dans le robot.
        /// </summary>
        /// <param name="maxDistanceMeters">Longueur du rayon ; rien n'est touché au-delà.</param>
        /// <returns>
        /// <see cref="ShotHitKind.None"/>, sans interroger la géométrie, si l'origine ou la direction
        /// n'est pas finie, si la direction est nulle, ou si la longueur n'est pas finie et positive.
        /// </returns>
        public static ShotResult Resolve(
            IWorldGeometry geometry,
            Vector3 origin,
            Vector3 direction,
            float maxDistanceMeters,
            IReadOnlyList<ShotTarget> targets,
            WeaponsConfig weapons,
            WeaponConfig weapon)
        {
            if (geometry == null)
            {
                throw new ArgumentNullException(nameof(geometry));
            }

            if (targets == null)
            {
                throw new ArgumentNullException(nameof(targets));
            }

            float length = direction.Length();
            if (!IsFinite(origin) || !IsFinite(direction) || !(length > 0f) || float.IsInfinity(length)
                || !(maxDistanceMeters > 0f) || float.IsInfinity(maxDistanceMeters))
            {
                return default;
            }

            Vector3 dir = direction / length;
            float limit = maxDistanceMeters;
            bool worldHit = geometry.Raycast(origin, dir, maxDistanceMeters, out GeometryHit wall);
            if (worldHit)
            {
                limit = MathF.Min(limit, wall.Distance);
            }

            int best = -1;
            float bestDistance = float.MaxValue;
            bool bestWeak = false;
            for (int i = 0; i < targets.Count; i++)
            {
                ShotTarget target = targets[i];
                if (!target.Targetable)
                {
                    continue;
                }

                bool body = RayIntersection.Cylinder(
                    origin, dir, target.Position, target.BodyRadiusMeters, target.BodyHeightMeters, out float bodyDistance)
                    && bodyDistance <= limit;
                bool weak = RayIntersection.Sphere(
                    origin, dir, target.WeakPointCenter, target.WeakPointRadiusMeters, out float weakDistance)
                    && (body || weakDistance <= limit);
                if (!body && !weak)
                {
                    continue;
                }

                float distance = MathF.Min(body ? bodyDistance : float.MaxValue, weak ? weakDistance : float.MaxValue);
                if (distance < bestDistance)
                {
                    best = i;
                    bestDistance = distance;
                    bestWeak = weak;
                }
            }

            if (best >= 0)
            {
                float damage = WeaponDamage.Compute(weapons, weapon, bestDistance, bestWeak);
                return new ShotResult(
                    ShotHitKind.Robot, origin + (dir * bestDistance), bestDistance, targets[best].RobotId, bestWeak, damage);
            }

            return worldHit
                ? new ShotResult(ShotHitKind.World, wall.Point, wall.Distance, 0, false, 0f)
                : default;
        }

        private static bool IsFinite(Vector3 v)
        {
            float sum = v.X + v.Y + v.Z;
            return !float.IsNaN(sum) && !float.IsInfinity(sum);
        }
    }
}
