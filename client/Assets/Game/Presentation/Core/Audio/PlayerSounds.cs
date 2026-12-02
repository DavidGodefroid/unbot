using System;
using System.Collections.Generic;

namespace Game.Presentation
{
    /// <summary>
    /// Recettes des sons du joueur et de l'interface (annexe C, « Son et haptique ») : armes,
    /// rechargement, impact sur le décor, dégâts reçus, soin, ramassage, niveau, relève. Synthétisés
    /// par <see cref="SoundBuffer"/>, déterministes, crête fixe : le volume du joueur et la réduction
    /// des tirs sur haut-parleur s'appliquent au moment de jouer (<see cref="FeedbackRouter"/>).
    /// </summary>
    public static class PlayerSounds
    {
        private static readonly SoundCue[] Supported =
        {
            SoundCue.PistolShot, SoundCue.AssaultRifleShot, SoundCue.SniperRifleShot, SoundCue.Reload, SoundCue.ImpactScenery,
            SoundCue.PlayerDamaged, SoundCue.Heal, SoundCue.Pickup, SoundCue.LevelUp, SoundCue.Revive,
        };

        /// <summary>Les sons du joueur, dans l'ordre où ils se préparent.</summary>
        public static IReadOnlyList<SoundCue> Cues => Supported;

        /// <summary>Crête relative : tirs pleins, le reste un peu en retrait, l'impact sur le décor discret.</summary>
        public static float Peak(SoundCue cue) => FeedbackRouter.IsShot(cue) ? RobotSounds.FullPeak : cue == SoundCue.ImpactScenery ? 0.5f : 0.7f;

        /// <summary>Priorité d'une voix (<see cref="VoicePool"/>) : les retours du joueur passent avant
        /// ceux des robots, l'impact sur le décor avec les impacts.</summary>
        public static int Priority(SoundCue cue) => cue == SoundCue.ImpactScenery ? 1 : 3;

        /// <summary>Échantillons du son, ou <c>null</c> si ce n'est pas un son du joueur.</summary>
        public static float[] Render(SoundCue cue)
        {
            uint seed = 0x5150u + ((uint)cue * 37u);
            SoundBuffer sound;
            switch (cue)
            {
                case SoundCue.PistolShot:
                    sound = new SoundBuffer(0.18f).Noise(0f, 0.12f, 5000f, 1200f, 1f, 0.0005f, 0.02f, seed)
                        .Tone(0f, 0.15f, 700f, 180f, Wave.Sine, 0.7f, 0.001f, 0.035f);
                    break;
                case SoundCue.AssaultRifleShot:
                    sound = new SoundBuffer(0.12f).Noise(0f, 0.1f, 9000f, 2500f, 1f, 0.0005f, 0.018f, seed)
                        .Tone(0f, 0.1f, 140f, 70f, Wave.Buzz, 0.6f, 0.001f, 0.025f);
                    break;
                case SoundCue.SniperRifleShot:
                    sound = new SoundBuffer(0.9f).Noise(0f, 0.05f, 14000f, 8000f, 1f, 0.0003f, 0.008f, seed)
                        .Tone(0f, 0.6f, 75f, 40f, Wave.Sine, 0.9f, 0.002f, 0.18f)
                        .Noise(0.03f, 0.85f, 900f, 120f, 0.5f, 0.02f, 0.3f, seed + 1u);
                    break;
                case SoundCue.Reload:
                    // Chargeur qui sort, puis qui claque en place.
                    sound = new SoundBuffer(0.45f).Noise(0f, 0.04f, 3000f, 1500f, 0.6f, 0.001f, 0.012f, seed)
                        .Tone(0.02f, 0.06f, 1800f, 1700f, Wave.Sine, 0.3f, 0.0005f, 0.015f)
                        .Noise(0.3f, 0.05f, 6000f, 2500f, 1f, 0.0005f, 0.01f, seed + 1u)
                        .Tone(0.3f, 0.1f, 2600f, 2400f, Wave.Buzz, 0.4f, 0.0005f, 0.02f);
                    break;
                case SoundCue.ImpactScenery:
                    sound = new SoundBuffer(0.12f).Noise(0f, 0.1f, 3500f, 600f, 1f, 0.0005f, 0.02f, seed)
                        .Tone(0f, 0.1f, 260f, 180f, Wave.Sine, 0.4f, 0.001f, 0.02f);
                    break;
                case SoundCue.PlayerDamaged:
                    // Coup sourd et grave, sans aigu : on le sent plus qu'on ne l'entend.
                    sound = new SoundBuffer(0.4f).Tone(0f, 0.35f, 110f, 55f, Wave.Sine, 1f, 0.002f, 0.12f)
                        .Noise(0f, 0.15f, 1200f, 250f, 0.5f, 0.001f, 0.04f, seed);
                    break;
                case SoundCue.Heal:
                    sound = Arpeggio(0.5f, 0.09f, 523.25f, 659.25f, 783.99f);
                    break;
                case SoundCue.Pickup:
                    sound = new SoundBuffer(0.22f).Tone(0f, 0.07f, 880f, 1320f, Wave.Sine, 0.8f, 0.002f, 0.04f)
                        .Tone(0.08f, 0.14f, 1760f, 1760f, Wave.Sine, 0.6f, 0.002f, 0.05f);
                    break;
                case SoundCue.LevelUp:
                    sound = Arpeggio(0.9f, 0.11f, 523.25f, 659.25f, 783.99f, 1046.5f);
                    break;
                case SoundCue.Revive:
                    sound = new SoundBuffer(0.7f).Tone(0f, 0.65f, 300f, 900f, Wave.Sine, 0.8f, 0.05f, 0f).Pulse(4f, 12f, 0.5f);
                    break;
                default:
                    return null;
            }

            return sound.Finish(Peak(cue));
        }

        /// <summary>Notes montantes, une toutes les <paramref name="step"/> secondes.</summary>
        private static SoundBuffer Arpeggio(float seconds, float step, params float[] notes)
        {
            var sound = new SoundBuffer(seconds);
            for (int i = 0; i < notes.Length; i++)
            {
                float start = i * step;
                sound.Tone(start, seconds - start, notes[i], notes[i], Wave.Sine, 0.6f, 0.003f, 0.12f)
                    .Tone(start, seconds - start, 2f * notes[i], 2f * notes[i], Wave.Sine, 0.15f, 0.003f, 0.06f);
            }

            return sound;
        }
    }
}
