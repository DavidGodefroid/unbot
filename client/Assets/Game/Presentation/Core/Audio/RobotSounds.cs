using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Presentation
{
    /// <summary>Sons d'un robot (annexe C, « Son et haptique »).</summary>
    public enum RobotSound
    {
        /// <summary>Tir de son arme : un par type.</summary>
        Shot = 0,
        /// <summary>Signal de visée qui monte en hauteur sur tout le temps de visée du type.</summary>
        Aim = 1,
        /// <summary>Atterrissage du largage.</summary>
        Arrival = 2,
        /// <summary>Pas mécanique (pied posé, maillon de chenille). L'Éclaireur vole : aucun.</summary>
        Step = 3,
        /// <summary>Explosion, sur toute la durée de l'état Détruit.</summary>
        Destroyed = 4,
        /// <summary>Balle sur le blindage.</summary>
        Impact = 5,
        /// <summary>Balle sur le point faible : plus clair et plus long.</summary>
        WeakImpact = 6,
    }

    /// <summary>
    /// Recettes des sons des robots, synthétisés par <see cref="SoundBuffer"/> : aucun fichier audio.
    /// Les durées liées au jeu viennent de <c>balance/robots.json</c> (temps de visée, durée de
    /// l'explosion). Chaque son sort à crête fixe (<see cref="Peak"/>) : le volume du joueur et la
    /// réduction des tirs sur haut-parleur s'appliquent au moment de jouer (<see cref="FeedbackRouter"/>).
    /// </summary>
    public static class RobotSounds
    {
        /// <summary>Durée du signal de visée au moins (s), si <c>aim_time_s</c> est nul.</summary>
        public const float MinAimSeconds = 0.05f;

        /// <summary>Crête d'un son plein, environ −1 dBFS.</summary>
        public const float FullPeak = 0.89f;

        /// <summary>Crête relative de chaque son : les pas restent discrets.</summary>
        public static float Peak(RobotSound sound) => sound switch
        {
            RobotSound.Step => 0.35f,
            RobotSound.Aim => 0.5f,
            RobotSound.Impact or RobotSound.WeakImpact => 0.6f,
            _ => FullPeak,
        };

        /// <summary>Priorité d'une voix (<see cref="VoicePool"/>) : les pas, la plus basse, ne coupent
        /// jamais un autre son ; les impacts passent après tirs, visées, atterrissages et explosions.</summary>
        public static int Priority(RobotSound sound) => sound switch
        {
            RobotSound.Step => 0,
            RobotSound.Impact or RobotSound.WeakImpact => 1,
            _ => 2,
        };

        /// <summary>Le son change avec le type du robot : tir, visée, pas. Atterrissage, explosion
        /// et impacts sont un seul clip pour tous les types.</summary>
        public static bool DependsOnType(RobotSound sound) => sound == RobotSound.Shot || sound == RobotSound.Aim || sound == RobotSound.Step;

        /// <summary>Type sous lequel le clip d'un son est rangé : le sien, ou un seul pour tous.</summary>
        public static RobotType ClipType(RobotSound sound, RobotType type) => DependsOnType(sound) ? type : RobotType.Scout;

        /// <summary>Tous les clips distincts à préparer (pendant le scan, avant le combat), sans doublon.</summary>
        public static IReadOnlyList<(RobotSound Sound, RobotType Type)> Catalog()
        {
            var clips = new List<(RobotSound, RobotType)>();
            foreach (RobotSound sound in (RobotSound[])Enum.GetValues(typeof(RobotSound)))
            {
                foreach (RobotType type in (RobotType[])Enum.GetValues(typeof(RobotType)))
                {
                    bool exists = !(sound == RobotSound.Step && type == RobotType.Scout);
                    if (exists && ClipType(sound, type) == type && !clips.Contains((sound, type)))
                    {
                        clips.Add((sound, type));
                    }
                }
            }

            return clips;
        }

        /// <summary>Échantillons du son à <see cref="SoundBuffer.SampleRate"/> Hz, ou <c>null</c> s'il
        /// n'existe pas pour ce type (pas de l'Éclaireur).</summary>
        public static float[] Render(RobotSound sound, RobotType type, RobotsConfig robots)
        {
            _ = robots ?? throw new ArgumentNullException(nameof(robots));
            type = ClipType(sound, type);
            uint seed = 0x1234u + ((uint)sound * 31u) + (uint)type;
            switch (sound)
            {
                case RobotSound.Shot:
                    return Shot(type, seed).Finish(Peak(sound));
                case RobotSound.Aim:
                    // Visée nulle ou plus longue que la limite d'un tampon : bornée, jamais d'exception.
                    float aim = Math.Clamp(robots[type].AimTimeSeconds, MinAimSeconds, SoundBuffer.MaxSeconds);
                    float top = type == RobotType.Marksman ? 2400f : 1500f;
                    return new SoundBuffer(aim).Tone(0f, aim, 500f, top, Wave.Sine, 1f, 0.02f, 0f).Pulse(5f, 18f, 0.6f).Finish(Peak(sound));
                case RobotSound.Arrival:
                    return new SoundBuffer(0.6f).Tone(0f, 0.55f, 70f, 40f, Wave.Sine, 1f, 0.002f, 0.15f)
                        .Noise(0f, 0.25f, 2500f, 300f, 0.6f, 0.002f, 0.06f, seed)
                        .Tone(0f, 0.55f, 523f, 523f, Wave.Sine, 0.15f, 0.001f, 0.2f)
                        .Tone(0f, 0.55f, 1371f, 1371f, Wave.Sine, 0.1f, 0.001f, 0.15f).Finish(Peak(sound));
                case RobotSound.Step:
                    return Step(type, seed)?.Finish(Peak(sound));
                case RobotSound.Destroyed:
                    float boom = Math.Clamp(robots.DestroyedDurationSeconds, MinAimSeconds, SoundBuffer.MaxSeconds);
                    var explosion = new SoundBuffer(boom).Noise(0f, boom, 4000f, 150f, 1f, 0.002f, 0.3f * boom, seed)
                        .Tone(0f, 0.8f * boom, 60f, 30f, Wave.Sine, 0.9f, 0.003f, 0.25f * boom);
                    for (int i = 0; i < 5; i++)
                    {
                        explosion.Noise((0.1f + (0.13f * i)) * boom, 0.03f, 6000f, 2000f, 0.5f, 0.0005f, 0.008f, seed + (uint)i + 1u);
                    }

                    return explosion.Finish(Peak(sound));
                case RobotSound.Impact:
                    return new SoundBuffer(0.15f).Tone(0f, 0.15f, 2100f, 2050f, Wave.Sine, 0.5f, 0.0005f, 0.04f)
                        .Tone(0f, 0.15f, 3350f, 3300f, Wave.Sine, 0.3f, 0.0005f, 0.03f)
                        .Noise(0f, 0.02f, 9000f, 4000f, 0.4f, 0.0005f, 0.005f, seed).Finish(Peak(sound));
                default:
                    return new SoundBuffer(0.3f).Tone(0f, 0.25f, 2500f, 600f, Wave.Buzz, 0.6f, 0.001f, 0.08f)
                        .Tone(0f, 0.3f, 3800f, 3800f, Wave.Sine, 0.3f, 0.001f, 0.1f)
                        .Noise(0f, 0.04f, 10000f, 5000f, 0.4f, 0.0005f, 0.01f, seed).Finish(Peak(sound));
            }
        }

        private static SoundBuffer Shot(RobotType type, uint seed)
        {
            switch (type)
            {
                case RobotType.Scout:
                    // Pistolet léger : claquement bref et « piou » descendant.
                    return new SoundBuffer(0.22f).Noise(0f, 0.12f, 6000f, 1500f, 1f, 0.001f, 0.025f, seed)
                        .Tone(0f, 0.2f, 1400f, 350f, Wave.Buzz, 0.6f, 0.002f, 0.05f);
                case RobotType.Soldier:
                    // Une balle de la rafale : sec et court, pour que trois se suivent à 0,15 s.
                    return new SoundBuffer(0.16f).Noise(0f, 0.14f, 8000f, 2000f, 1f, 0.001f, 0.03f, seed)
                        .Tone(0f, 0.12f, 220f, 110f, Wave.Sine, 0.5f, 0.001f, 0.03f);
                case RobotType.Brute:
                    // Fusil à pompe : souffle grave et long.
                    return new SoundBuffer(0.5f).Noise(0f, 0.45f, 3000f, 400f, 1f, 0.002f, 0.09f, seed)
                        .Tone(0f, 0.35f, 90f, 45f, Wave.Sine, 0.9f, 0.002f, 0.12f);
                default:
                    // Fusil de précision : claquement aigu puis longue traîne qui descend.
                    return new SoundBuffer(0.8f).Noise(0f, 0.06f, 12000f, 6000f, 1f, 0.0005f, 0.01f, seed)
                        .Tone(0f, 0.7f, 1800f, 120f, Wave.Buzz, 0.35f, 0.001f, 0.25f)
                        .Noise(0.02f, 0.7f, 1500f, 300f, 0.4f, 0.01f, 0.25f, seed + 1u);
            }
        }

        private static SoundBuffer Step(RobotType type, uint seed)
        {
            switch (type)
            {
                case RobotType.Soldier:
                    return new SoundBuffer(0.12f).Tone(0f, 0.1f, 180f, 120f, Wave.Sine, 0.6f, 0.001f, 0.02f)
                        .Noise(0f, 0.05f, 5000f, 2000f, 0.5f, 0.0005f, 0.01f, seed);
                case RobotType.Marksman:
                    return new SoundBuffer(0.1f).Tone(0f, 0.08f, 260f, 200f, Wave.Sine, 0.5f, 0.001f, 0.015f)
                        .Noise(0f, 0.04f, 7000f, 3000f, 0.5f, 0.0005f, 0.008f, seed);
                case RobotType.Brute:
                    return new SoundBuffer(0.15f).Noise(0f, 0.12f, 1800f, 600f, 0.7f, 0.001f, 0.03f, seed)
                        .Tone(0f, 0.15f, 95f, 80f, Wave.Buzz, 0.4f, 0.001f, 0.04f);
                default:
                    return null;
            }
        }
    }
}
