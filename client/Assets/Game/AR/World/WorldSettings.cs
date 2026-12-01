using System;

namespace Game.AR.World
{
    /// <summary>
    /// Réglages du sol, de la grille de navigation et des requêtes de <c>ArWorldGeometry</c>.
    /// Les valeurs par défaut sont celles de l'annexe E de la spec ; celles que la spec ne
    /// chiffre pas sont signalées « à confirmer sur appareil ». Les classes en gardent une copie
    /// validée : les modifier ensuite est sans effet.
    /// </summary>
    public sealed class WorldSettings
    {
        /// <summary>Un plan n'est un candidat au sol que s'il est au moins à cette distance sous
        /// la caméra, en mètres. À confirmer sur appareil.</summary>
        public float FloorMinDrop { get; set; } = 0.3f;

        /// <summary>Deux plans dont les hauteurs diffèrent de moins que cela forment un même
        /// niveau, et un plan à moins que cela du sol en fait partie, en mètres.</summary>
        public float FloorLevelTolerance { get; set; } = 0.05f;

        /// <summary>Repli sans plan : les voxels pleins sont cherchés jusqu'à cette distance sous
        /// la caméra, en mètres.</summary>
        public float FloorSearchDrop { get; set; } = 2.5f;

        /// <summary>Repli sans plan : seuls les voxels à moins de cette distance horizontale de
        /// la caméra comptent, en mètres.</summary>
        public float FloorSearchRadius { get; set; } = 4f;

        /// <summary>Repli sans plan : nombre minimal de voxels pleins dans la couche retenue
        /// (100 voxels de 10 cm font 1 m²).</summary>
        public int FloorMinVoxels { get; set; } = 100;

        /// <summary>Une nouvelle estimation du sol ne remplace l'ancienne que si elle s'en écarte
        /// de plus que cela, en mètres : le repère du jeu ne tremble pas.</summary>
        public float FloorHysteresis { get; set; } = 0.02f;

        /// <summary>Côté d'une case de navigation, en mètres.</summary>
        public float NavCellSize { get; set; } = 0.2f;

        /// <summary>Bas de la tranche qui doit être vide au-dessus d'une case libre, en mètres
        /// au-dessus du sol.</summary>
        public float NavSliceMin { get; set; } = 0.2f;

        /// <summary>Haut de cette tranche.</summary>
        public float NavSliceMax { get; set; } = 1.8f;

        /// <summary>Rayon couvert par la grille d'occupation autour du joueur, en mètres. La
        /// grille de navigation ne va pas plus loin, sauf <see cref="PlaneFloorBeyondGrid"/>.</summary>
        public float GridRadius { get; set; } = 15f;

        /// <summary>Vrai : une case sans obstacle où un voxel plein est mesuré à la hauteur du
        /// sol est un sol détecté, même hors de tout plan.</summary>
        public bool VoxelFloorSupport { get; set; } = true;

        /// <summary>Demi-épaisseur de la bande de hauteur où un voxel plein est du sol, en mètres.</summary>
        public float VoxelFloorBand { get; set; } = 0.1f;

        /// <summary>Plus grand dégagement d'obstacle mémorisé par case, en mètres. Une requête
        /// qui demande plus est ramenée à cette valeur.</summary>
        public float MaxClearance { get; set; } = 1f;

        /// <summary>Vrai : au-delà de <see cref="GridRadius"/>, une case entièrement couverte par
        /// un plan horizontal à la hauteur du sol est un sol détecté, jusqu'à
        /// <see cref="PlaneFloorMaxDistance"/>. Aucun obstacle n'y est connu : voir le README.
        /// Proposition pour le point ouvert de l'ADR 0002, désactivée tant qu'une ADR ne l'a pas actée.</summary>
        public bool PlaneFloorBeyondGrid { get; set; }

        /// <summary>Distance maximale d'une case validée par les plans seuls, en mètres.</summary>
        public float PlaneFloorMaxDistance { get; set; } = 50f;

        /// <summary>Hauteur visée au-dessus d'un point d'apparition pour décider s'il est en vue,
        /// en mètres. Même valeur que <c>FakeWorldGeometry.SpawnSightHeight</c>.</summary>
        public float SpawnSightHeight { get; set; } = 1f;

        /// <summary>Si la caméra n'est pas au-dessus d'une case libre (penchée sur une table,
        /// collée à un mur), la zone du joueur part de la case libre la plus proche à moins de
        /// cette distance, en mètres. 0 : comportement strict de <c>FakeWorldGeometry</c>.</summary>
        public float PlayerSnapRadius { get; set; } = 0.6f;

        /// <summary>Copie validée de ces réglages.</summary>
        /// <exception cref="ArgumentException">Une valeur est hors de son domaine.</exception>
        public WorldSettings ValidatedCopy()
        {
            // Une somme finie prouve que chaque terme est fini (ni NaN ni infini).
            float sum = FloorMinDrop + FloorLevelTolerance + FloorSearchDrop + FloorSearchRadius + FloorHysteresis
                + NavCellSize + NavSliceMin + NavSliceMax + GridRadius + VoxelFloorBand + MaxClearance
                + PlaneFloorMaxDistance + SpawnSightHeight + PlayerSnapRadius;
            bool finite = !float.IsNaN(sum) && !float.IsInfinity(sum);
            bool floorOk = FloorMinDrop >= 0f && FloorLevelTolerance >= 0f && FloorSearchDrop > FloorMinDrop
                && FloorSearchRadius > 0f && FloorMinVoxels >= 1 && FloorHysteresis >= 0f;
            bool navOk = NavCellSize > 0f && NavSliceMax > NavSliceMin && GridRadius > 0f && VoxelFloorBand > 0f
                && MaxClearance >= 0f && PlaneFloorMaxDistance >= GridRadius && PlayerSnapRadius >= 0f;
            if (!finite || !floorOk || !navOk)
            {
                throw new ArgumentException("Réglages du monde hors domaine.");
            }

            return (WorldSettings)MemberwiseClone();
        }
    }
}
