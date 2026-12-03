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
        private readonly bool[] _loaned = new bool[Enum.GetValues(typeof(WeaponId)).Length];

        /// <summary>Faux pour un joueur mort, à terre ou en récupération : il ne déclenche ni ne ramasse rien.</summary>
        public bool IsAlive { get; set; } = true;

        public int Health { get; set; }

        /// <summary>Position de la caméra ; seules X et Z comptent pour les distances.</summary>
        public Vector3 Position { get; set; }

        /// <summary>Direction du réticule (axe avant de la caméra), normalisée. Ne sert qu'au ramassage
        /// au réticule du niveau D (ADR 0016) ; nulle, elle ne vise rien.</summary>
        public Vector3 Aim { get; set; }

        public IReadOnlyList<WeaponId> UnlockedWeapons { get; set; } = Array.Empty<WeaponId>();

        /// <summary>Vrai si cette arme est prêtée par une caisse d'arme. Plusieurs armes peuvent
        /// l'être à la fois, chacune jusqu'à la mort du joueur.</summary>
        public bool IsLoaned(WeaponId weapon) => _loaned[(int)weapon];

        public void SetLoaned(WeaponId weapon, bool loaned) => _loaned[(int)weapon] = loaned;

        /// <summary>Munitions en réserve, hors chargeur.</summary>
        public int GetReserve(WeaponId weapon) => _reserves[(int)weapon];

        public void SetReserve(WeaponId weapon, int reserve) => _reserves[(int)weapon] = reserve;

        /// <summary>Arme équipée : débloquée ou prêtée.</summary>
        public bool Carries(WeaponId weapon)
        {
            if (_loaned[(int)weapon])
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
    /// <remarks>
    /// Pour que tout l'intervalle serve, une distance de départ est tirée uniformément dans
    /// [min, max) par un <see cref="IRandom.NextFloat"/>, toujours tiré ; la géométrie rend les points
    /// les plus proches à partir de cette distance. S'il n'y en a aucun de valide, la recherche
    /// repart de la distance minimale. Les candidats sont revérifiés (case praticable, distance dans
    /// l'intervalle) ; s'il en reste, un <see cref="IRandom.NextInt"/> choisit parmi eux.
    /// </remarks>
    public static class PickupPlacement
    {
        /// <summary>Candidats demandés à la géométrie par recherche : borne technique, pas un réglage de jeu.</summary>
        public const int DefaultMaxCandidates = 8;

        /// <summary>Extérieur : surface jouable strictement supérieure au seuil (ADR 0001, point 11).</summary>
        public static bool IsOutdoor(PickupsConfig pickups, float playableAreaSquareMeters)
        {
            _ = pickups ?? throw new ArgumentNullException(nameof(pickups));
            return playableAreaSquareMeters > pickups.OutdoorMinPlayableAreaSquareMeters;
        }

        /// <summary>Cherche un point autour de <paramref name="around"/> ; rend faux s'il n'y en a aucun de valide.</summary>
        /// <param name="pickups">Réglages des objets.</param>
        /// <param name="around">Position du joueur.</param>
        /// <param name="geometry">Géométrie du monde réel.</param>
        /// <param name="random">Hasard de la simulation.</param>
        /// <param name="scratch">Liste de travail réutilisée par l'appelant, vidée ici.</param>
        /// <param name="point">Point retenu, si la méthode rend vrai.</param>
        /// <param name="maxCandidates">Points demandés à la géométrie par recherche.</param>
        public static bool TryFindPoint(
            PickupsConfig pickups,
            Vector3 around,
            IWorldGeometry geometry,
            IRandom random,
            List<Vector3> scratch,
            out Vector3 point,
            int maxCandidates = DefaultMaxCandidates)
        {
            return TryFindPoint(pickups, around, geometry, random, scratch, out point, indoorOnly: false, maxCandidates);
        }

        /// <summary>Même recherche ; avec <paramref name="indoorOnly"/>, toujours à la distance intérieure,
        /// quelle que soit la surface jouable (niveau D, ADR 0016 : le joueur ne se déplace pas).</summary>
        public static bool TryFindPoint(
            PickupsConfig pickups,
            Vector3 around,
            IWorldGeometry geometry,
            IRandom random,
            List<Vector3> scratch,
            out Vector3 point,
            bool indoorOnly,
            int maxCandidates = DefaultMaxCandidates)
        {
            _ = pickups ?? throw new ArgumentNullException(nameof(pickups));
            _ = geometry ?? throw new ArgumentNullException(nameof(geometry));
            _ = random ?? throw new ArgumentNullException(nameof(random));
            _ = scratch ?? throw new ArgumentNullException(nameof(scratch));

            FloatRange range = !indoorOnly && IsOutdoor(pickups, geometry.PlayableArea) ? pickups.OutdoorDistanceMeters : pickups.IndoorDistanceMeters;
            float max = Math.Min(range.Max, pickups.MaxDistanceMeters);
            float from = range.Min + (random.NextFloat() * (max - range.Min));
            int valid = Collect(around, from, range.Min, max, geometry, scratch, maxCandidates);
            if (valid == 0 && from > range.Min)
            {
                valid = Collect(around, range.Min, range.Min, max, geometry, scratch, maxCandidates);
            }

            point = valid == 0 ? default : scratch[random.NextInt(0, valid)];
            return valid > 0;
        }

        /// <summary>Met en tête de <paramref name="scratch"/> les points valides et rend leur nombre.</summary>
        private static int Collect(Vector3 around, float from, float min, float max, IWorldGeometry geometry, List<Vector3> scratch, int maxCandidates)
        {
            scratch.Clear();
            geometry.FindSpawnPoints(new SpawnQuery(around, from, max, 0f, preferOutOfSight: false, maxCandidates), scratch);
            int valid = 0;
            for (int i = 0; i < scratch.Count; i++)
            {
                float dx = scratch[i].X - around.X;
                float dz = scratch[i].Z - around.Z;
                float distance = MathF.Sqrt((dx * dx) + (dz * dz));
                if (distance >= min && distance <= max && geometry.IsWalkable(scratch[i]))
                {
                    scratch[valid++] = scratch[i];
                }
            }

            return valid;
        }
    }
}
