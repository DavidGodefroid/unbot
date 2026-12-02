using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;

namespace Game.Presentation
{
    /// <summary>Animation simple d'un robot (M2 : formes simples, pas de squelette).</summary>
    public enum RobotAnimation
    {
        /// <summary>Effet de largage ; <see cref="RobotDisplay.Progress"/> de 0 à 1.</summary>
        Arriving = 0,
        Moving = 1,
        Covering = 2,

        /// <summary>Visée : laser visible ; <see cref="RobotDisplay.Progress"/> de 0 à 1.</summary>
        Aiming = 3,
        Firing = 4,

        /// <summary>Explosion ; <see cref="RobotDisplay.Progress"/> de 0 à 1 avant la disparition.</summary>
        Destroyed = 5,
    }

    /// <summary>Ce que la présentation lit d'un robot après un pas de simulation.</summary>
    public readonly struct RobotSample
    {
        public RobotSample(uint id, RobotConfig config, RobotState state, Vector3 position, float yaw, float aimProgress, float stateSeconds)
            : this(id, config, state, position, yaw, aimProgress, stateSeconds, config?.Health ?? 0)
        {
        }

        public RobotSample(uint id, RobotConfig config, RobotState state, Vector3 position, float yaw, float aimProgress, float stateSeconds, int health)
        {
            Id = id;
            Config = config ?? throw new ArgumentNullException(nameof(config));
            State = state;
            Position = position;
            Yaw = yaw;
            AimProgress = aimProgress;
            StateSeconds = stateSeconds;
            Health = health;
        }

        public uint Id { get; }

        public RobotConfig Config { get; }

        public RobotState State { get; }

        /// <summary>Convention de <see cref="RobotBody"/> : pied d'un robot au sol, centre de l'Éclaireur.</summary>
        public Vector3 Position { get; }

        public float Yaw { get; }

        public float AimProgress { get; }

        public float StateSeconds { get; }

        /// <summary>Vie restante : sa baisse déclenche l'éclat d'impact sur le robot.</summary>
        public int Health { get; }

        public static RobotSample Of(Robot robot)
        {
            return new RobotSample(robot.Id, robot.Config, robot.State, robot.Position, robot.Yaw, robot.AimProgress, robot.StateSeconds, robot.Health);
        }
    }

    /// <summary>Modèle d'affichage d'un robot : deux derniers pas, animation, laser.</summary>
    public sealed class RobotDisplay
    {
        internal RobotDisplay(uint id, RobotConfig config, RobotsConfig robots)
        {
            Id = id;
            Config = config;
            Robots = robots;
        }

        public uint Id { get; }

        public RobotConfig Config { get; }

        /// <summary>Réglages communs des robots (durées de largage, d'explosion, intervalle de rafale).</summary>
        public RobotsConfig Robots { get; }

        public RobotType Type => Config.Type;

        public Vector3 PreviousPosition { get; internal set; }

        public Vector3 Position { get; internal set; }

        public float PreviousYaw { get; internal set; }

        public float Yaw { get; internal set; }

        public RobotAnimation Animation { get; internal set; }

        /// <summary>De 0 à 1 : largage, visée ou explosion ; 0 pour les autres animations.</summary>
        public float Progress { get; internal set; }

        /// <summary>Secondes passées dans l'état de la simulation (tir : moment de chaque balle d'une rafale).</summary>
        public float StateSeconds { get; internal set; }

        /// <summary>Vie restante au dernier pas.</summary>
        public int Health { get; internal set; }

        /// <summary>Dernier impact reçu : compteur, point touché (repère de la simulation), point faible ou non.</summary>
        public int HitSerial { get; internal set; }

        public Vector3 HitPosition { get; internal set; }

        public bool HitWeakPoint { get; internal set; }

        /// <summary>Laser de visée affiché (animation <see cref="RobotAnimation.Aiming"/>).</summary>
        public bool LaserVisible => Animation == RobotAnimation.Aiming;

        /// <summary>Bout du laser : la caméra visée.</summary>
        public Vector3 LaserEnd { get; internal set; }

        /// <summary>Hauteur de la base du corps sous la position (zéro au sol) : la vue construit
        /// ses formes à partir de la base.</summary>
        public float BaseOffset => RobotBody.BaseOffset(Config);

        /// <summary>Position affichée, entre les deux derniers pas.</summary>
        public Vector3 DisplayPosition(float alpha) => Vector3.Lerp(PreviousPosition, Position, Clamp01(alpha));

        /// <summary>Lacet affiché, par le plus court chemin entre les deux derniers pas.</summary>
        public float DisplayYaw(float alpha) => RobotViewModel.LerpAngle(PreviousYaw, Yaw, alpha);

        /// <summary>Canon de <c>Game.Core</c> (sur l'axe) à la position affichée. Le laser affiché part,
        /// lui, du bout du canon du modèle (<see cref="RobotEffects.Laser"/>).</summary>
        public Vector3 LaserStart(float alpha) => RobotBody.MuzzleOf(Config, DisplayPosition(alpha));

        internal bool Seen { get; set; }

        private static float Clamp01(float alpha) => float.IsNaN(alpha) ? 0f : Math.Clamp(alpha, 0f, 1f);
    }

    /// <summary>
    /// Modèles d'affichage des robots, mis à jour après chaque pas de simulation. Un robot nouveau
    /// apparaît à sa position sans glisser ; un robot retiré par la simulation (après son
    /// explosion) disparaît de <see cref="Robots"/>.
    /// </summary>
    public sealed class RobotViewModel
    {
        private const float TwoPi = 2f * MathF.PI;
        private readonly RobotsConfig _config;
        private readonly List<RobotDisplay> _robots = new List<RobotDisplay>();

        public RobotViewModel(RobotsConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        /// <summary>Robots à afficher, dans l'ordre de leur apparition.</summary>
        public IReadOnlyList<RobotDisplay> Robots => _robots;

        /// <summary>Interpolation d'angle (radians) par le plus court chemin ; jamais au-delà des bornes.</summary>
        public static float LerpAngle(float from, float to, float alpha)
        {
            float t = float.IsNaN(alpha) ? 0f : Math.Clamp(alpha, 0f, 1f);
            float delta = (to - from) % TwoPi;
            if (delta > MathF.PI)
            {
                delta -= TwoPi;
            }
            else if (delta < -MathF.PI)
            {
                delta += TwoPi;
            }

            return from + (delta * t);
        }

        /// <summary>Lit les robots de la simulation après un pas.</summary>
        public void Capture(IReadOnlyList<Robot> robots, Vector3 laserTarget)
        {
            BeginCapture();
            for (int i = 0; robots != null && i < robots.Count; i++)
            {
                Track(RobotSample.Of(robots[i]), laserTarget);
            }

            EndCapture();
        }

        /// <summary>Début d'une lecture : les robots non suivis d'ici <see cref="EndCapture"/> sont retirés.</summary>
        public void BeginCapture()
        {
            foreach (RobotDisplay display in _robots)
            {
                display.Seen = false;
            }
        }

        public void Track(in RobotSample sample, Vector3 laserTarget)
        {
            RobotDisplay display = Find(sample.Id);
            if (display == null)
            {
                display = new RobotDisplay(sample.Id, sample.Config, _config) { Position = sample.Position, Yaw = sample.Yaw };
                _robots.Add(display);
            }

            display.PreviousPosition = display.Position;
            display.PreviousYaw = display.Yaw;
            display.Position = sample.Position;
            display.Yaw = sample.Yaw;
            display.Animation = AnimationOf(sample.State);
            display.Progress = display.Animation == RobotAnimation.Arriving ? Ratio(sample.StateSeconds, _config.ArrivalDurationSeconds)
                : display.Animation == RobotAnimation.Aiming ? Math.Clamp(sample.AimProgress, 0f, 1f)
                : display.Animation == RobotAnimation.Destroyed ? Ratio(sample.StateSeconds, _config.DestroyedDurationSeconds)
                : 0f;
            display.LaserEnd = laserTarget;
            display.StateSeconds = sample.StateSeconds;
            display.Health = sample.Health;
            display.Seen = true;
        }

        /// <summary>Un tir du joueur a touché le robot (<c>GameEventKind.RobotHit</c> : <c>Id</c>,
        /// <c>Position</c>, <c>Flag</c> = point faible) : l'effet d'impact se place là. Sans cet appel,
        /// seule la baisse de vie fait briller le robot.</summary>
        public void ObserveHit(uint id, Vector3 position, bool weakPoint)
        {
            RobotDisplay display = Find(id);
            if (display != null)
            {
                display.HitSerial++;
                display.HitPosition = position;
                display.HitWeakPoint = weakPoint;
            }
        }

        public void EndCapture()
        {
            _robots.RemoveAll(display => !display.Seen);
        }

        public static RobotAnimation AnimationOf(RobotState state)
        {
            switch (state)
            {
                case RobotState.Arriving:
                    return RobotAnimation.Arriving;
                case RobotState.InCover:
                    return RobotAnimation.Covering;
                case RobotState.Aiming:
                    return RobotAnimation.Aiming;
                case RobotState.Firing:
                    return RobotAnimation.Firing;
                case RobotState.Destroyed:
                    return RobotAnimation.Destroyed;
                default:
                    return RobotAnimation.Moving;
            }
        }

        private static float Ratio(float value, float full) => full > 0f ? Math.Clamp(value / full, 0f, 1f) : 1f;

        private RobotDisplay Find(uint id)
        {
            foreach (RobotDisplay display in _robots)
            {
                if (display.Id == id)
                {
                    return display;
                }
            }

            return null;
        }
    }
}
