using System;

namespace Game.Presentation
{
    /// <summary>Forme d'onde d'un oscillateur.</summary>
    public enum Wave
    {
        Sine = 0,
        /// <summary>Carré adouci (tanh d'un sinus) : timbre de bourdonnement mécanique, peu de repliement.</summary>
        Buzz = 1,
    }

    /// <summary>
    /// Synthèse sonore en C# pur, mono, sans fichier audio : on additionne des couches (oscillateur à
    /// glissement de hauteur, bruit filtré à fréquence de coupure glissante), chacune avec son
    /// enveloppe, puis <see cref="Finish"/> adoucit les bords et normalise la crête. Les calculs se font
    /// en flottants sans borne : rien n'est écrêté, la normalisation ramène la crête sous 1 (Unity :
    /// « les échantillons doivent être entre −1 et 1 », <c>AudioClip.SetData</c>). Déterministe : le
    /// bruit vient d'un générateur à graine (xorshift), jamais de <c>System.Random</c>.
    /// </summary>
    public sealed class SoundBuffer
    {
        public const int SampleRate = 44100;

        /// <summary>Durée d'un tampon au plus (s).</summary>
        public const float MaxSeconds = 10f;

        /// <summary>Fondu d'entrée et de sortie contre les clics (s).</summary>
        public const float FadeSeconds = 0.003f;

        private readonly float[] _samples;

        public SoundBuffer(float seconds)
        {
            if (!(seconds > 0f) || seconds > MaxSeconds)
            {
                throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "Durée de 0 à 10 s attendue.");
            }

            _samples = new float[Math.Max(1, (int)MathF.Round(seconds * SampleRate))];
        }

        /// <summary>Oscillateur de <paramref name="from"/> à <paramref name="to"/> Hz (glissement
        /// exponentiel), attaque linéaire puis décroissance exponentielle de constante
        /// <paramref name="decay"/> s (0 : tenue jusqu'au bout).</summary>
        public SoundBuffer Tone(float start, float length, float from, float to, Wave wave, float gain, float attack, float decay)
        {
            double phase = 0d;
            int first = Index(start), last = Math.Min(_samples.Length, Index(start + length));
            for (int i = first; i < last; i++)
            {
                float t = (i - first) / (float)SampleRate;
                float frequency = from * MathF.Pow(to / from, t / length);
                phase += 2d * Math.PI * frequency / SampleRate;
                float value = (float)Math.Sin(phase);
                value = wave == Wave.Buzz ? MathF.Tanh(3f * value) / MathF.Tanh(3f) : value;
                _samples[i] += gain * value * Envelope(t, attack, decay);
            }

            return this;
        }

        /// <summary>Bruit blanc passé dans un filtre passe-bas à un pôle dont la coupure glisse de
        /// <paramref name="from"/> à <paramref name="to"/> Hz ; même enveloppe que <see cref="Tone"/>.</summary>
        public SoundBuffer Noise(float start, float length, float from, float to, float gain, float attack, float decay, uint seed)
        {
            uint state = seed == 0u ? 0x9E3779B9u : seed;
            float filtered = 0f;
            int first = Index(start), last = Math.Min(_samples.Length, Index(start + length));
            for (int i = first; i < last; i++)
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                float white = ((state & 0xFFFFFFu) / 8388608f) - 1f;
                float t = (i - first) / (float)SampleRate;
                float cutoff = from * MathF.Pow(to / from, t / length);
                float k = 1f - MathF.Exp(-2f * MathF.PI * cutoff / SampleRate);
                filtered += k * (white - filtered);
                _samples[i] += gain * filtered * Envelope(t, attack, decay);
            }

            return this;
        }

        /// <summary>Modulation d'amplitude (bips) dont la cadence passe de <paramref name="from"/> à
        /// <paramref name="to"/> Hz sur toute la durée ; <paramref name="depth"/> de 0 à 1.</summary>
        public SoundBuffer Pulse(float from, float to, float depth)
        {
            double phase = 0d;
            for (int i = 0; i < _samples.Length; i++)
            {
                float rate = from + ((to - from) * i / _samples.Length);
                phase += 2d * Math.PI * rate / SampleRate;
                _samples[i] *= 1f - (depth * 0.5f * (1f + (float)Math.Cos(phase)));
            }

            return this;
        }

        /// <summary>Fondus aux deux bords, puis crête ramenée exactement à <paramref name="peak"/> (≤ 1).</summary>
        public float[] Finish(float peak)
        {
            if (!(peak > 0f && peak <= 1f))
            {
                throw new ArgumentOutOfRangeException(nameof(peak), peak, "Crête de 0 à 1 attendue.");
            }

            int fade = Math.Min(_samples.Length / 2, Index(FadeSeconds));
            float max = 0f;
            for (int i = 0; i < _samples.Length; i++)
            {
                int edge = Math.Min(i, _samples.Length - 1 - i);
                _samples[i] *= edge < fade ? edge / (float)fade : 1f;
                max = MathF.Max(max, MathF.Abs(_samples[i]));
            }

            var result = new float[_samples.Length];
            for (int i = 0; i < result.Length && max > 0f; i++)
            {
                result[i] = _samples[i] * (peak / max);
            }

            return result;
        }

        private static int Index(float seconds) => Math.Max(0, (int)MathF.Round(seconds * SampleRate));

        private static float Envelope(float t, float attack, float decay)
        {
            float rise = attack > 0f ? MathF.Min(1f, t / attack) : 1f;
            return decay > 0f ? rise * MathF.Exp(-MathF.Max(0f, t - attack) / decay) : rise;
        }
    }
}
