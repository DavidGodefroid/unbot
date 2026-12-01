using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Spawning
{
    /// <summary>
    /// État d'un joueur lu par <see cref="PickupDirector"/>. La simulation en garde une instance
    /// par joueur et la met à jour avant chaque pas ; le directeur ne la modifie jamais.
    /// </summary>
    public sealed class PickupPlayerState
    {
        private readonly int[] _reserves = new int[Enum.GetValues(typeof(WeaponId)).Length];

        /// <summary>Faux pour un joueur mort, à terre ou en récupération : il ne déclenche ni ne ramasse rien.</summary>
        public bool IsAlive { get; set; } = true;

        public int Health { get; set; }

        public int Level { get; set; } = 1;

        /// <summary>Position de la caméra ; seules X et Z comptent pour les distances.</summary>
        public Vector3 Position { get; set; }

        public IReadOnlyList<WeaponId> UnlockedWeapons { get; set; } = Array.Empty<WeaponId>();

        /// <summary>Arme prêtée par une caisse d'arme, jusqu'à la mort du joueur.</summary>
        public WeaponId? LoanedWeapon { get; set; }

        /// <summary>Munitions en réserve, hors chargeur.</summary>
        public int GetReserve(WeaponId weapon) => _reserves[(int)weapon];

        public void SetReserve(WeaponId weapon, int reserve) => _reserves[(int)weapon] = reserve;

        /// <summary>Arme équipée : débloquée ou prêtée.</summary>
        public bool Carries(WeaponId weapon)
        {
            if (LoanedWeapon == weapon)
            {
                return true;
            }

            for (int i = 0; i < UnlockedWeapons.Count; i++)
            {
                if (UnlockedWeapons[i] == weapon)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Choix du point où poser un objet (section 2, « Vie, soin, mort », et section 7) : sur le
    /// sol détecté, à 3–8 m du joueur en intérieur, 15–50 m en extérieur, jamais au-delà de 50 m.
    /// Les distances sont horizontales.
    /// </summary>
    public static class PickupPlacement
    {
        // Candidats demandés à la géométrie : marge technique, pas un réglage de jeu.
        private const int MaxCandidates = 8;

        /// <summary>Extérieur : surface jouable strictement supérieure au seuil (ADR 0001, point 11).</summary>
        public static bool IsOutdoor(PickupsConfig pickups, float playableAreaSquareMeters)
        {
            _ = pickups ?? throw new ArgumentNullException(nameof(pickups));
            return playableAreaSquareMeters > pickups.OutdoorMinPlayableAreaSquareMeters;
        }

        /// <summary>
        /// Cherche un point autour de <paramref name="around"/>. Les candidats de la géométrie sont
        /// revérifiés (case praticable, distance dans l'intervalle) ; s'il en reste, un
        /// <see cref="IRandom.NextInt"/> choisit parmi eux, sinon rien n'est tiré et la méthode rend faux.
        /// </summary>
        /// <param name="pickups">Réglages des objets.</param>
        /// <param name="around">Position du joueur.</param>
        /// <param name="geometry">Géométrie du monde réel.</param>
        /// <param name="random">Hasard de la simulation.</param>
        /// <param name="scratch">Liste de travail réutilisée par l'appelant, vidée ici.</param>
        /// <param name="point">Point retenu, si la méthode rend vrai.</param>
        public static bool TryFindPoint(
            PickupsConfig pickups, Vector3 around, IWorldGeometry geometry, IRandom random, List<Vector3> scratch, out Vector3 point)
        {
            _ = pickups ?? throw new ArgumentNullException(nameof(pickups));
            _ = geometry ?? throw new ArgumentNullException(nameof(geometry));
            _ = random ?? throw new ArgumentNullException(nameof(random));
            _ = scratch ?? throw new ArgumentNullException(nameof(scratch));

            FloatRange range = IsOutdoor(pickups, geometry.PlayableArea) ? pickups.OutdoorDistanceMeters : pickups.IndoorDistanceMeters;
            float max = Math.Min(range.Max, pickups.MaxDistanceMeters);
            scratch.Clear();
            geometry.FindSpawnPoints(new SpawnQuery(around, range.Min, max, 0f, preferOutOfSight: false, MaxCandidates), scratch);

            int valid = 0;
            for (int i = 0; i < scratch.Count; i++)
            {
                float dx = scratch[i].X - around.X;
                float dz = scratch[i].Z - around.Z;
                float distance = MathF.Sqrt((dx * dx) + (dz * dz));
                if (distance >= range.Min && distance <= max && geometry.IsWalkable(scratch[i]))
                {
                    scratch[valid++] = scratch[i];
                }
            }

            point = valid == 0 ? default : scratch[random.NextInt(0, valid)];
            return valid > 0;
        }
    }
}
