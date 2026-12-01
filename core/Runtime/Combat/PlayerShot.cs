using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Combat
{
    /// <summary>Une balle partie pendant un pas : ce qu'il faut pour l'afficher et la déclarer au serveur.</summary>
    public readonly struct FiredShot
    {
        public FiredShot(WeaponId weapon, Vector3 origin, Vector3 direction, ShotResult result)
        {
            Weapon = weapon;
            Origin = origin;
            Direction = direction;
            Result = result;
        }

        public WeaponId Weapon { get; }

        /// <summary>Position de la caméra au moment du tir.</summary>
        public Vector3 Origin { get; }

        /// <summary>Direction unitaire de la balle, dispersion comprise.</summary>
        public Vector3 Direction { get; }

        public ShotResult Result { get; }
    }

    /// <summary>Enchaîne un pas d'armes complet pour la boucle de simulation.</summary>
    public static class PlayerShot
    {
        /// <summary>
        /// Avance l'arsenal d'un pas et, si une balle part, tire sa direction dans le cône de
        /// dispersion autour de l'axe de la caméra puis résout le tir sur la portée maximale de
        /// <c>weapons.json</c>. Rend vrai si une balle est partie ; <paramref name="shot"/> la décrit.
        /// Le hasard n'est consommé (deux valeurs) que lorsqu'une balle part.
        /// </summary>
        public static bool Step(
            PlayerArsenal arsenal,
            float dt,
            in WeaponInput input,
            in Pose camera,
            IRandom random,
            IWorldGeometry geometry,
            IReadOnlyList<ShotTarget> targets,
            out FiredShot shot)
        {
            if (arsenal == null)
            {
                throw new ArgumentNullException(nameof(arsenal));
            }

            shot = default;
            if (!arsenal.Tick(dt, input))
            {
                return false;
            }

            Vector3 direction = SpreadCone.Sample(camera.Forward, arsenal.LastShotSpreadDegrees, random);
            ShotResult result = ShotResolver.Resolve(
                geometry,
                camera.Position,
                direction,
                arsenal.Weapons.MaxShotDistanceMeters,
                targets,
                arsenal.Weapons,
                arsenal.EquippedConfig);
            shot = new FiredShot(arsenal.Equipped, camera.Position, direction, result);
            return true;
        }
    }
}
