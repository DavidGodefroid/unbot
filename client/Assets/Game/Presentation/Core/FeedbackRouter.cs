using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;

namespace Game.Presentation
{
    /// <summary>Sons de l'annexe C, « Son et haptique » : un par événement. Les fichiers viennent d'un autre lot.</summary>
    public enum SoundCue
    {
        None = 0,
        PistolShot,
        AssaultRifleShot,
        SniperRifleShot,
        Reload,

        /// <summary>Visée d'un robot : la hauteur monte sur <see cref="FeedbackCue.Seconds"/>.</summary>
        RobotAim,

        /// <summary>Fin anticipée de la visée de <see cref="FeedbackCue.RobotId"/> : couper <see cref="RobotAim"/>.</summary>
        RobotAimStopped,
        RobotShot,
        ImpactScenery,
        ImpactRobot,
        RobotDestroyed,
        PlayerDamaged,
        Heal,
        Pickup,
        LevelUp,

        /// <summary>Relève d'un coéquipier : escouade seulement, aucun événement solo ne l'émet.</summary>
        Revive,
    }

    /// <summary>Retour haptique (annexe C) : léger au tir, fort au dégât reçu, double impulsion à la mort.</summary>
    public enum HapticPattern
    {
        None = 0,
        Light,
        Strong,
        DoublePulse,
    }

    /// <summary>Un son et/ou une vibration à jouer.</summary>
    public readonly struct FeedbackCue
    {
        public FeedbackCue(SoundCue sound, HapticPattern haptic, float volume, bool spatial, Vector3 position, uint robotId, float seconds)
        {
            Sound = sound;
            Haptic = haptic;
            Volume = volume;
            Spatial = spatial;
            Position = position;
            RobotId = robotId;
            Seconds = seconds;
        }

        public SoundCue Sound { get; }
        public HapticPattern Haptic { get; }
        /// <summary>De 0 à 1, réglage du joueur et réduction sur haut-parleur compris.</summary>
        public float Volume { get; }
        /// <summary>Son placé en <see cref="Position"/> (repère de la simulation), sinon joué sans position.</summary>
        public bool Spatial { get; }
        public Vector3 Position { get; }
        public uint RobotId { get; }
        /// <summary>Durée du son de visée : le temps de visée du robot.</summary>
        public float Seconds { get; }
    }

    /// <summary>Ce qui joue les retours : sons et vibrations de la plateforme (autre lot).</summary>
    public interface IFeedbackOutput
    {
        void Play(in FeedbackCue cue);
    }

    /// <summary>Les champs d'un <see cref="GameEvent"/> utiles au routage, type du robot résolu.</summary>
    public readonly struct FeedbackEvent
    {
        public FeedbackEvent(GameEventKind kind, uint id = 0, int detail = 0, WeaponId weapon = default, Vector3 position = default, Vector3 direction = default, float value = 0f, RobotType? robot = null)
        {
            Kind = kind;
            Id = id;
            Detail = detail;
            Weapon = weapon;
            Position = position;
            Direction = direction;
            Value = value;
            Robot = robot;
        }

        public GameEventKind Kind { get; }
        public uint Id { get; }
        public int Detail { get; }
        public WeaponId Weapon { get; }
        public Vector3 Position { get; }
        public Vector3 Direction { get; }
        public float Value { get; }
        /// <summary>Type du robot qui commence à viser, s'il est encore dans la liste.</summary>
        public RobotType? Robot { get; }
        public static FeedbackEvent From(in GameEvent e, IReadOnlyList<Robot> robots)
        {
            RobotType? type = null;
            for (int i = 0; e.Kind == GameEventKind.RobotAimStarted && robots != null && i < robots.Count; i++)
            {
                if (robots[i].Id == e.Id)
                {
                    type = robots[i].Type;
                }
            }

            return new FeedbackEvent(e.Kind, e.Id, e.Detail, e.Weapon, e.Position, e.Direction, e.Value, type);
        }
    }

    /// <summary>
    /// Routage pur événement de jeu → son et haptique (annexe C). Les réglages du joueur s'appliquent
    /// ici : volume, haptique coupée ; sur haut-parleur, TOUS les tirs, du joueur comme des robots,
    /// sont joués moins fort (section 7, ADR 0009). Le son de visée d'un robot est coupé s'il est
    /// détruit en visant, et toute visée en cours l'est à la pause et à la mort.
    /// Aucune allocation : chaque retour est remis tout de suite à <see cref="IFeedbackOutput"/>.
    /// </summary>
    public sealed class FeedbackRouter
    {
        private readonly RobotsConfig _robots;
        private readonly PresentationSettings _presentation;
        private readonly PlayerSettings _player;
        private readonly IFeedbackOutput _output;
        /// <summary>Robots dont le son de visée peut encore jouer ; capacité fixée d'avance.</summary>
        private readonly List<uint> _aiming = new List<uint>(MaxAiming);
        private bool _reloading;
        private bool _paused;

        /// <summary>Visées suivies au plus ; au-delà, une visée de plus n'est pas suivie.</summary>
        public const int MaxAiming = 32;

        public FeedbackRouter(RobotsConfig robots, PresentationSettings presentation, PlayerSettings player, IFeedbackOutput output)
        {
            _robots = robots ?? throw new ArgumentNullException(nameof(robots));
            _presentation = presentation ?? throw new ArgumentNullException(nameof(presentation));
            _player = player ?? throw new ArgumentNullException(nameof(player));
            _output = output ?? throw new ArgumentNullException(nameof(output));
        }

        /// <summary>
        /// Écouteurs branchés : les tirs gardent leur volume plein. Faux par défaut (réduction, le cas
        /// prudent). NON RENSEIGNÉ : Unity 6000.3 n'expose pas la sortie audio en cours. Android :
        /// <c>AudioManager.getDevices(GET_DEVICES_OUTPUTS)</c> par <c>AndroidJavaObject</c> (types
        /// casque filaire, Bluetooth A2DP, USB), sans greffon ; iOS : <c>AVAudioSession.currentRoute</c>,
        /// qui demande un greffon natif Objective-C, donc une décision humaine.
        /// </summary>
        public bool Headphones { get; set; }

        public static SoundCue ShotOf(WeaponId weapon)
        {
            return weapon == WeaponId.AssaultRifle ? SoundCue.AssaultRifleShot
                : weapon == WeaponId.SniperRifle ? SoundCue.SniperRifleShot
                : SoundCue.PistolShot;
        }

        public void Route(in GameEvent e, IReadOnlyList<Robot> robots) => Route(FeedbackEvent.From(e, robots));

        public void Route(in FeedbackEvent e)
        {
            switch (e.Kind)
            {
                case GameEventKind.PlayerShot:
                    Emit(ShotOf(e.Weapon), HapticPattern.Light, false, e.Position, e.Id, 0f, true);
                    if (e.Detail == (int)ShotHitKind.World)
                    {
                        Emit(SoundCue.ImpactScenery, HapticPattern.None, true, e.Position + (e.Direction * e.Value), 0, 0f, false);
                    }

                    break;
                case GameEventKind.RobotHit:
                    Emit(SoundCue.ImpactRobot, HapticPattern.None, true, e.Position, e.Id, 0f, false);
                    break;
                case GameEventKind.RobotDestroyed:
                    Emit(SoundCue.RobotDestroyed, HapticPattern.None, true, e.Position, e.Id, 0f, false);
                    if (StopTracking(e.Id))
                    {
                        // Détruit en visant : sa visée ne finira jamais d'elle-même.
                        Emit(SoundCue.RobotAimStopped, HapticPattern.None, true, e.Position, e.Id, 0f, false);
                    }

                    break;
                case GameEventKind.RobotAimStarted:
                    float seconds = e.Robot.HasValue ? _robots[e.Robot.Value].AimTimeSeconds : 0f;
                    if (_aiming.Count < MaxAiming && !_aiming.Contains(e.Id))
                    {
                        _aiming.Add(e.Id);
                    }

                    Emit(SoundCue.RobotAim, HapticPattern.None, true, e.Position, e.Id, seconds, false);
                    break;
                case GameEventKind.RobotAimInterrupted:
                    StopTracking(e.Id);
                    Emit(SoundCue.RobotAimStopped, HapticPattern.None, true, e.Position, e.Id, 0f, false);
                    break;
                case GameEventKind.RobotShot:
                    // Le tir clôt la visée ; un tir de robot est un tir (ADR 0009).
                    StopTracking(e.Id);
                    Emit(SoundCue.RobotShot, HapticPattern.None, true, e.Position, e.Id, 0f, true);
                    break;
                case GameEventKind.PlayerDamaged:
                    Emit(SoundCue.PlayerDamaged, HapticPattern.Strong, false, e.Position, e.Id, 0f, false);
                    break;
                case GameEventKind.PlayerHealed:
                    Emit(SoundCue.Heal, HapticPattern.None, false, e.Position, 0, 0f, false);
                    break;
                case GameEventKind.PickupCollected:
                    Emit(SoundCue.Pickup, HapticPattern.None, false, e.Position, 0, 0f, false);
                    break;
                case GameEventKind.LevelUp:
                    Emit(SoundCue.LevelUp, HapticPattern.None, false, Vector3.Zero, 0, 0f, false);
                    break;
                case GameEventKind.PlayerDied:
                    Emit(SoundCue.None, HapticPattern.DoublePulse, false, Vector3.Zero, 0, 0f, false);
                    StopAllAims();
                    break;
            }
        }

        /// <summary>À chaque image : le rechargement n'a pas d'événement, son début se lit dans l'état.</summary>
        public void ObserveReload(bool reloading)
        {
            if (reloading && !_reloading)
            {
                Emit(SoundCue.Reload, HapticPattern.None, false, Vector3.Zero, 0, 0f, false);
            }

            _reloading = reloading;
        }

        /// <summary>À chaque image : à l'entrée en pause (du joueur ou de sécurité), toute visée se tait.</summary>
        public void ObservePause(bool paused)
        {
            if (paused && !_paused)
            {
                StopAllAims();
            }

            _paused = paused;
        }

        private bool StopTracking(uint robotId)
        {
            int index = _aiming.IndexOf(robotId);
            if (index >= 0)
            {
                _aiming.RemoveAt(index);
            }

            return index >= 0;
        }

        private void StopAllAims()
        {
            for (int i = 0; i < _aiming.Count; i++)
            {
                Emit(SoundCue.RobotAimStopped, HapticPattern.None, false, Vector3.Zero, _aiming[i], 0f, false);
            }

            _aiming.Clear();
        }

        private void Emit(SoundCue sound, HapticPattern haptic, bool spatial, Vector3 position, uint robotId, float seconds, bool shot)
        {
            float volume = _player.Volume * (shot && !Headphones ? _presentation.SpeakerShotVolume : 1f);
            sound = volume > 0f ? sound : SoundCue.None;
            haptic = _player.Haptics ? haptic : HapticPattern.None;
            if (sound != SoundCue.None || haptic != HapticPattern.None)
            {
                _output.Play(new FeedbackCue(sound, haptic, volume, spatial, position, robotId, seconds));
            }
        }
    }
}
