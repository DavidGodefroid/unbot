using System;

namespace Game.AR.Occupancy
{
    /// <summary>Confiance d'une mesure de profondeur, ramenée à trois niveaux par l'adaptateur.</summary>
    public enum DepthConfidence : byte
    {
        Low = 0,
        Medium = 1,
        High = 2,
    }

    /// <summary>
    /// Réglages de la grille d'occupation. Les valeurs par défaut sont celles de l'annexe E de
    /// la spec. La grille en garde une copie à sa construction : les modifier ensuite est sans effet.
    /// </summary>
    public sealed class OccupancySettings
    {
        /// <summary>Côté d'un voxel, en mètres.</summary>
        public float VoxelSize { get; set; } = 0.1f;

        /// <summary>Côté d'un bloc creux, en voxels. Puissance de deux, de 2 à 64.</summary>
        public int BlockSize { get; set; } = 16;

        /// <summary>Plafond du compteur d'un voxel, de 1 à 255.</summary>
        public int CounterMax { get; set; } = 8;

        /// <summary>Un voxel est plein quand son compteur atteint cette valeur.</summary>
        public int FullThreshold { get; set; } = 3;

        /// <summary>Les blocs dont le centre est plus loin du joueur sont supprimés, en mètres.</summary>
        public float KeepRadius { get; set; } = 15f;

        /// <summary>Longueur ignorée à chaque bout d'un segment par <c>IsLineClear</c>, en mètres.</summary>
        public float LineEndMargin { get; set; } = 0.2f;

        /// <summary>Nombre d'échantillons pris dans la largeur d'une image de profondeur.</summary>
        public int SampleColumns { get; set; } = 80;

        /// <summary>Nombre d'échantillons pris dans la hauteur d'une image de profondeur.</summary>
        public int SampleRows { get; set; } = 60;

        /// <summary>Profondeur minimale d'une mesure retenue, en mètres.</summary>
        public float MinDepth { get; set; } = 0.3f;

        /// <summary>Profondeur maximale d'une mesure retenue, en mètres.</summary>
        public float MaxDepth { get; set; } = 8f;

        /// <summary>Confiance minimale d'une mesure retenue.</summary>
        public DepthConfidence MinConfidence { get; set; } = DepthConfidence.Medium;

        /// <summary>Pas du parcours qui vide les voxels entre la caméra et la mesure, en mètres.
        /// Au moins un quart de <see cref="VoxelSize"/> : en dessous, le parcours coûte plus
        /// sans vider un voxel de plus.</summary>
        public float CarveStep { get; set; } = 0.1f;

        /// <summary>Le parcours s'arrête à cette distance avant la mesure, en mètres.</summary>
        public float CarveStopBeforeHit { get; set; } = 0.15f;

        /// <summary>Plus petit <see cref="CarveStep"/> accepté, en côtés de voxel.</summary>
        public const float MinCarveStepInVoxels = 0.25f;

        /// <summary>Copie validée de ces réglages.</summary>
        /// <exception cref="ArgumentException">Une valeur est hors de son domaine.</exception>
        public OccupancySettings ValidatedCopy()
        {
            bool blockOk = BlockSize >= 2 && BlockSize <= 64 && (BlockSize & (BlockSize - 1)) == 0;
            bool countersOk = CounterMax >= 1 && CounterMax <= 255 && FullThreshold >= 1 && FullThreshold <= CounterMax;
            // Une somme finie prouve que chaque terme est fini (ni NaN ni infini).
            float sum = VoxelSize + KeepRadius + LineEndMargin + MinDepth + MaxDepth + CarveStep + CarveStopBeforeHit;
            bool finite = !float.IsNaN(sum) && !float.IsInfinity(sum);
            bool lengthsOk = finite && VoxelSize > 0f && KeepRadius > 0f && LineEndMargin >= 0f
                && CarveStep >= MinCarveStepInVoxels * VoxelSize && CarveStopBeforeHit >= 0f && MinDepth >= 0f
                && MaxDepth > MinDepth;
            if (!blockOk || !countersOk || !lengthsOk || SampleColumns < 1 || SampleRows < 1)
            {
                throw new ArgumentException("Réglages de grille d'occupation hors domaine.");
            }

            return (OccupancySettings)MemberwiseClone();
        }
    }
}
