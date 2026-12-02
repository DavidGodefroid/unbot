using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using UnityEngine;

namespace Game.Presentation
{
    /// <summary>
    /// Sortie des sons des robots et du joueur : les clips sont synthétisés par <see cref="RobotSounds"/> pendant
    /// le scan (<see cref="PrepareNext"/>, un clip par image : jusqu'à 5,5 ms chacun mesurés sur PC),
    /// un par son et par type quand le son en dépend, un seul sinon (<see cref="RobotSounds.Catalog"/>),
    /// puis joués spatialisés à la position du robot (annexe C). Une voix libre d'abord, sinon la
    /// moins prioritaire (<see cref="VoicePool"/>) : un pas ne coupe jamais un tir. Le volume reçu est déjà celui du joueur, tirs réduits sur
    /// haut-parleur compris (<see cref="FeedbackRouter"/>, ADR 0009). Le signal de visée a sa source
    /// par robot, coupée à <see cref="SoundCue.RobotAimStopped"/>. Les sons du joueur (armes,
    /// rechargement, dégâts, soin, ramassage, niveau, relève) viennent de <see cref="PlayerSounds"/>,
    /// préparés après ceux des robots ; l'haptique n'est pas traitée ici. ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// </summary>
    public sealed class SynthFeedbackOutput : MonoBehaviour, IFeedbackOutput
    {
        private const int Voices = 16;
        private readonly Dictionary<(RobotSound, RobotType), AudioClip> _clips = new Dictionary<(RobotSound, RobotType), AudioClip>();
        private readonly IReadOnlyList<(RobotSound Sound, RobotType Type)> _catalog = RobotSounds.Catalog();
        private readonly Dictionary<SoundCue, AudioClip> _playerClips = new Dictionary<SoundCue, AudioClip>();
        private int _prepared;
        private VoicePool _pool;
        private readonly Dictionary<uint, AudioSource> _aims = new Dictionary<uint, AudioSource>();
        private readonly List<AudioSource> _idleAims = new List<AudioSource>();
        private AudioSource[] _voices;
        private RobotsConfig _robots;
        private Func<System.Numerics.Vector3, System.Numerics.Vector3> _toScene;

        /// <param name="robots">Réglages des robots (durée de visée de chaque type, de l'explosion).</param>
        /// <param name="toScene">Repère du jeu vers repère de la scène.</param>
        public static SynthFeedbackOutput Create(RobotsConfig robots, Func<System.Numerics.Vector3, System.Numerics.Vector3> toScene)
        {
            SynthFeedbackOutput output = new GameObject("Robot Sounds").AddComponent<SynthFeedbackOutput>();
            output._robots = robots ?? throw new ArgumentNullException(nameof(robots));
            output._toScene = toScene ?? (v => v);
            output._voices = new AudioSource[Voices];
            output._pool = new VoicePool(Voices);
            for (int i = 0; i < Voices; i++)
            {
                output._voices[i] = output.Source();
            }

            return output;
        }

        /// <summary>Synthétise le clip suivant du catalogue. À appeler à chaque image du scan ;
        /// faux quand tout est prêt.</summary>
        public bool PrepareNext()
        {
            PresentationMarkers.PrepareSound.Begin();
            try
            {
                return PrepareNextCore();
            }
            finally
            {
                PresentationMarkers.PrepareSound.End();
            }
        }

        private bool PrepareNextCore()
        {
            int total = _catalog.Count + PlayerSounds.Cues.Count;
            if (_prepared < _catalog.Count)
            {
                Clip(_catalog[_prepared].Sound, _catalog[_prepared].Type);
            }
            else if (_prepared < total)
            {
                PlayerClip(PlayerSounds.Cues[_prepared - _catalog.Count]);
            }

            _prepared = Math.Min(_prepared + 1, total);
            return _prepared < total;
        }

        public void Play(in FeedbackCue cue)
        {
            if (cue.Sound == SoundCue.RobotAimStopped)
            {
                if (_aims.TryGetValue(cue.RobotId, out AudioSource aim))
                {
                    aim.Stop();
                    _aims.Remove(cue.RobotId);
                    _idleAims.Add(aim);
                }

                return;
            }

            RobotSound? sound = FeedbackRouter.RobotSoundOf(cue.Sound);
            AudioClip clip = sound.HasValue ? (cue.Robot.HasValue ? Clip(sound.Value, cue.Robot.Value) : null) : PlayerClip(cue.Sound);
            if (clip == null)
            {
                return;
            }

            int priority = sound.HasValue ? RobotSounds.Priority(sound.Value) : PlayerSounds.Priority(cue.Sound);
            AudioSource source = sound == RobotSound.Aim ? AimSource(cue.RobotId) : Voice(priority, clip.length);
            if (source == null)
            {
                return;
            }

            source.spatialBlend = cue.Spatial ? 1f : 0f;
            source.transform.position = SceneShapes.ToUnity(_toScene(cue.Position));
            source.clip = clip;
            source.volume = cue.Volume;
            source.Play();
        }

        /// <summary>Voix choisie par <see cref="VoicePool"/>, ou <c>null</c> : toutes jouent plus important.</summary>
        private AudioSource Voice(int priority, float seconds)
        {
            int voice = _pool.Acquire(Time.unscaledTimeAsDouble, seconds, priority);
            return voice < 0 ? null : _voices[voice];
        }

        private AudioClip Clip(RobotSound sound, RobotType type)
        {
            type = RobotSounds.ClipType(sound, type);
            if (!_clips.TryGetValue((sound, type), out AudioClip clip))
            {
                float[] samples = RobotSounds.Render(sound, type, _robots);
                if (samples != null)
                {
                    clip = AudioClip.Create(sound + " " + type, samples.Length, 1, SoundBuffer.SampleRate, false);
                    clip.SetData(samples, 0);
                }

                _clips.Add((sound, type), clip);
            }

            return clip;
        }

        private AudioClip PlayerClip(SoundCue cue)
        {
            if (!_playerClips.TryGetValue(cue, out AudioClip clip))
            {
                float[] samples = PlayerSounds.Render(cue);
                if (samples != null)
                {
                    clip = AudioClip.Create(cue.ToString(), samples.Length, 1, SoundBuffer.SampleRate, false);
                    clip.SetData(samples, 0);
                }

                _playerClips.Add(cue, clip);
            }

            return clip;
        }

        private AudioSource AimSource(uint robotId)
        {
            if (!_aims.TryGetValue(robotId, out AudioSource source))
            {
                if (_idleAims.Count > 0)
                {
                    source = _idleAims[_idleAims.Count - 1];
                    _idleAims.RemoveAt(_idleAims.Count - 1);
                }
                else
                {
                    source = Source();
                }

                _aims.Add(robotId, source);
            }

            return source;
        }

        /// <summary>Source spatialisée : pas d'effet Doppler, atténuation logarithmique de 1 à 30 m.</summary>
        private AudioSource Source()
        {
            var child = new GameObject("Voice");
            child.transform.SetParent(transform, false);
            AudioSource source = child.AddComponent<AudioSource>();
            source.dopplerLevel = 0f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = 1f;
            source.maxDistance = 30f;
            source.loop = false;
            return source;
        }
    }
}
