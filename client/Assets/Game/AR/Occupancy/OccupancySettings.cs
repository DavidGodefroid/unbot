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

    /// <summary>Règle d'intégration d'une image de profondeur dans les compteurs.</summary>
    public enum IntegrationRule : byte
    {
        /// <summary>Annexe E à la lettre : +1 par mesure sur le voxel touché, -1 par rayon sur
        /// chaque voxel traversé jusqu'à <see cref="OccupancySettings.CarveStopBeforeHit"/> de
        /// la mesure. Un mur vu en incidence rasante est vidé par les rayons qui le longent.</summary>
        Literal = 0,

        /// <summary>Comme <see cref="Literal"/>, mais un voxel qui reçoit au moins une mesure
        /// dans l'image n'est pas décrémenté par les rayons de cette image.</summary>
        HitProtects = 1,

        /// <summary><see cref="HitProtects"/>, plus deux corrections tirées de l'orientation
        /// locale de la surface, estimée sur les mesures voisines : le rayon s'arrête aussi à un
        /// voxel au moins du plan de la surface touchée, en plus de la marge
        /// <see cref="OccupancySettings.CarveStopBeforeHit"/> le long du rayon (un rayon rasant
        /// s'arrête donc bien avant sa mesure et ne vide pas les voxels du mur qu'il longe), et
        /// la mesure est enfoncée de
        /// <see cref="OccupancySettings.HitInset"/> dans la surface avant de choisir le voxel
        /// touché. Une mesure isolée entre deux sauts de profondeur (pixel mixte au bord d'un
        /// objet) ne touche aucun voxel ; son rayon vide quand même ce qu'il traverse.</summary>
        SurfaceAware = 2,
    }

    /// <summary>
    /// Réglages de la grille d'occupation. Les valeurs par défaut sont celles de l'annexe E de
    /// la spec, sauf la règle d'intégration : <see cref="IntegrationRule.SurfaceAware"/> par
    /// défaut (ADR 0004), la lecture littérale restant disponible. La grille en garde une copie à sa construction : les modifier ensuite est sans effet.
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

        /// <summary>Le parcours s'arrête à cette distance avant la mesure, le long du rayon, en
        /// mètres. Avec <see cref="IntegrationRule.SurfaceAware"/>, il s'arrête aussi à un voxel
        /// au moins du plan de la surface touchée (ADR 0004).</summary>
        public float CarveStopBeforeHit { get; set; } = 0.15f;

        /// <summary>Règle d'intégration. <see cref="IntegrationRule.SurfaceAware"/> par défaut
        /// (ADR 0004) ; <see cref="IntegrationRule.Literal"/> rend la lecture littérale de
        /// l'annexe E.</summary>
        public IntegrationRule Rule { get; set; } = IntegrationRule.SurfaceAware;

        /// <summary>Règle <see cref="IntegrationRule.SurfaceAware"/> : profondeur dont la mesure
        /// est enfoncée dans la surface, le long de sa normale, en mètres. La matière est
        /// derrière la surface mesurée : sans cela, une face posée sur une limite de voxel
        /// remplit aussi le voxel libre devant elle, et le bruit de mesure fait de même pour une
        /// face proche d'une limite. À garder au-dessus du bruit de profondeur attendu, et sous
        /// la taille d'un voxel.</summary>
        public float HitInset { get; set; } = 0.02f;

        /// <summary>Règle <see cref="IntegrationRule.SurfaceAware"/> : écart de profondeur
        /// toléré, en mètres, entre un échantillon et le prolongement de ses deux voisins pour
        /// qu'ils soient sur le même plan (s'y ajoute 1 % de la profondeur). Trois fois le bruit
        /// de profondeur attendu (1 cm), loin des décimètres d'un pixel mixte. À ajuster au test
        /// sur appareil (ADR 0004).</summary>
        public float SameSurfaceTolerance { get; set; } = 0.03f;

        /// <summary>Règle <see cref="IntegrationRule.SurfaceAware"/> : un écart au voisin plus
        /// grand que ce multiple de l'écart entre les deux voisins du même côté, et que
        /// <see cref="MinJumpInVoxels"/>, est un saut de profondeur (bord d'objet). Au moins 1.
        /// À ajuster au test sur appareil (ADR 0004).</summary>
        public float JumpRatio { get; set; } = 2f;

        /// <summary>Règle <see cref="IntegrationRule.SurfaceAware"/> : plus petit saut de
        /// profondeur, en côtés de voxel. Strictement positif. À ajuster au test sur appareil
        /// (ADR 0004).</summary>
        public float MinJumpInVoxels { get; set; } = 1f;

        /// <summary>Règle <see cref="IntegrationRule.SurfaceAware"/> : une mesure est comptée
        /// dans le voxel suivant le long de la normale si celui-ci reçoit, dans la même image, au
        /// moins ce multiple de ses mesures (bruit devant une surface). De 1 à 65 536. À ajuster au
        /// test sur appareil (ADR 0004).</summary>
        public int NoisyHitRatio { get; set; } = 4;

        /// <summary>Réglage technique, hors de <c>balance/</c> : une image de profondeur nouvelle
        /// sur ce nombre est lue et intégrée, les autres sont sautées sans être lues. 1 (défaut) :
        /// toutes ; 2 : une sur deux, repli des niveaux A et B si <c>Unbot.AR.Integrate</c>
        /// dépasse 4 ms en médiane sur l'appareil de niveau B de référence
        /// (docs/device-tests/M3.md, ADR 0003 amendée). De 1 à 2.</summary>
        public int DepthFrameStep { get; set; } = 1;

        /// <summary>Plus petit <see cref="CarveStep"/> accepté, en côtés de voxel.</summary>
        public const float MinCarveStepInVoxels = 0.25f;

        /// <summary>Copie validée de ces réglages.</summary>
        /// <exception cref="ArgumentException">Une valeur est hors de son domaine.</exception>
        public OccupancySettings ValidatedCopy()
        {
            bool blockOk = BlockSize >= 2 && BlockSize <= 64 && (BlockSize & (BlockSize - 1)) == 0;
            bool countersOk = CounterMax >= 1 && CounterMax <= 255 && FullThreshold >= 1 && FullThreshold <= CounterMax;
            // Une somme finie prouve que chaque terme est fini (ni NaN ni infini).
            float sum = VoxelSize + KeepRadius + LineEndMargin + MinDepth + MaxDepth + CarveStep + CarveStopBeforeHit + HitInset
                + SameSurfaceTolerance + JumpRatio + MinJumpInVoxels;
            bool finite = !float.IsNaN(sum) && !float.IsInfinity(sum);
            bool lengthsOk = finite && VoxelSize > 0f && KeepRadius > 0f && LineEndMargin >= 0f
                && CarveStep >= MinCarveStepInVoxels * VoxelSize && CarveStopBeforeHit >= 0f && MinDepth >= 0f
                && MaxDepth > MinDepth && HitInset >= 0f && HitInset < VoxelSize;
            bool surfaceOk = finite && SameSurfaceTolerance >= 0f && JumpRatio >= 1f && MinJumpInVoxels > 0f && NoisyHitRatio >= 1 && NoisyHitRatio <= 65536;
            bool ruleOk = Rule <= IntegrationRule.SurfaceAware && surfaceOk;
            bool stepOk = DepthFrameStep >= 1 && DepthFrameStep <= 2;
            if (!blockOk || !countersOk || !lengthsOk || !ruleOk || !stepOk || SampleColumns < 1 || SampleRows < 1)
            {
                throw new ArgumentException("Réglages de grille d'occupation hors domaine.");
            }

            return (OccupancySettings)MemberwiseClone();
        }
    }
}
