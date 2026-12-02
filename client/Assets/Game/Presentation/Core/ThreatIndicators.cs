using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;

namespace Game.Presentation
{
    public enum ThreatArrowKind
    {
        /// <summary>Rouge : un robot en Visée est hors champ.</summary>
        Aiming = 0,

        /// <summary>Blanche : direction d'un dégât reçu.</summary>
        Damage = 1,

        /// <summary>Marque rouge discrète au bord de l'écran, du côté d'un robot en Visée qui est
        /// dans le cadre : le signal sonore de visée a toujours son double visuel au bord de
        /// l'écran (section 7, accessibilité), même son coupé ou robot caché par le décor.</summary>
        AimingInView = 2,
    }

    /// <summary>Une flèche du bord de l'écran.</summary>
    public readonly struct ThreatArrow
    {
        public ThreatArrow(ThreatArrowKind kind, uint robotId, EdgeArrow arrow, float strength)
        {
            Kind = kind;
            RobotId = robotId;
            Arrow = arrow;
            Strength = strength;
        }

        public ThreatArrowKind Kind { get; }

        public uint RobotId { get; }

        public EdgeArrow Arrow { get; }

        /// <summary>De 0 à 1 : avancement de la visée pour une flèche rouge, temps d'affichage
        /// restant pour une blanche (elle s'efface).</summary>
        public float Strength { get; }
    }

    /// <summary>Un robot en Visée sur le joueur, vu par l'escouade : centre du corps, avancement de 0 à 1.</summary>
    public readonly struct AimingThreat
    {
        public AimingThreat(uint robotId, Vector3 body, float progress)
        {
            RobotId = robotId;
            Body = body;
            Progress = progress;
        }

        public uint RobotId { get; }

        public Vector3 Body { get; }

        public float Progress { get; }
    }

    /// <summary>
    /// Flèches au bord de l'écran (annexe C, « HUD de combat » ; section 7, accessibilité : le
    /// signal sonore de visée est doublé d'un indicateur visuel directionnel). Rouges : un robot
    /// en Visée dont le corps n'est pas dans le cadre ; exactement derrière, elle pointe vers le
    /// haut (<see cref="ScreenProjection.OnAxisDirection"/>). Dans le cadre, une marque discrète
    /// (<see cref="ThreatArrowKind.AimingInView"/>) au bord, de son côté : chaque robot en Visée a
    /// exactement un indicateur rouge. Blanches : le tireur d'un dégât reçu,
    /// pendant <see cref="PresentationSettings.DamageArrowSeconds"/> ; elles suivent le tireur
    /// quand le joueur tourne, et disparaissent à la mort et à la récupération. Pas de blanche
    /// pour un tireur dans l'axe de la caméra (aucune direction) ni pour un robot qui a déjà sa
    /// rouge : une seule flèche par robot, la rouge d'abord. Une mise à jour sans événement
    /// n'alloue rien. En escouade, mêmes règles, nourries par <c>Game.App</c> : robots qui visent le
    /// joueur local (<see cref="Update(IReadOnlyList{AimingThreat}, Vector3, Quaternion, ViewFrustum, float)"/>),
    /// dégâts reçus (<see cref="Damaged"/>), mort (<see cref="ClearDamage"/>).
    /// </summary>
    public sealed class ThreatIndicators
    {
        private readonly PresentationSettings _settings;
        private readonly List<ThreatArrow> _arrows = new List<ThreatArrow>();
        private readonly List<DamageSource> _damage = new List<DamageSource>();

        public ThreatIndicators(PresentationSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        /// <summary>Flèches à afficher : les rouges par ordre de robot, puis les blanches par ancienneté.</summary>
        public IReadOnlyList<ThreatArrow> Arrows => _arrows;

        /// <param name="robots">Robots de la simulation.</param>
        /// <param name="events">Événements émis depuis la dernière mise à jour.</param>
        /// <param name="cameraPosition">Position de la caméra, même repère que les robots.</param>
        /// <param name="cameraRotation">Orientation de la caméra.</param>
        /// <param name="frustum">Ouverture de la caméra.</param>
        /// <param name="deltaSeconds">Temps écoulé hors pause.</param>
        public void Update(
            IReadOnlyList<Robot> robots,
            IReadOnlyList<GameEvent> events,
            Vector3 cameraPosition,
            Quaternion cameraRotation,
            ViewFrustum frustum,
            float deltaSeconds)
        {
            Decay(deltaSeconds);
            for (int i = 0; events != null && i < events.Count; i++)
            {
                GameEvent gameEvent = events[i];
                if (gameEvent.Kind == GameEventKind.PlayerDamaged)
                {
                    Damaged(gameEvent.Id, gameEvent.Position);
                }
                else if (gameEvent.Kind == GameEventKind.PlayerRecovered || gameEvent.Kind == GameEventKind.PlayerDied)
                {
                    ClearDamage();
                }
            }

            _arrows.Clear();
            for (int i = 0; robots != null && i < robots.Count; i++)
            {
                Robot robot = robots[i];
                if (robot.State == RobotState.Aiming)
                {
                    AddAiming(robot.Id, RobotBody.CenterOf(robot.Config, robot.Position), robot.AimProgress, cameraPosition, cameraRotation, frustum);
                }
            }

            AddDamage(cameraPosition, cameraRotation, frustum);
        }

        /// <summary>Escouade : robots qui visent le joueur local, dégâts déjà signalés par <see cref="Damaged"/>.</summary>
        public void Update(IReadOnlyList<AimingThreat> aiming, Vector3 cameraPosition, Quaternion cameraRotation, ViewFrustum frustum, float deltaSeconds)
        {
            Decay(deltaSeconds);
            _arrows.Clear();
            for (int i = 0; aiming != null && i < aiming.Count; i++)
            {
                AddAiming(aiming[i].RobotId, aiming[i].Body, aiming[i].Progress, cameraPosition, cameraRotation, frustum);
            }

            AddDamage(cameraPosition, cameraRotation, frustum);
        }

        /// <summary>Dégât reçu de <paramref name="robotId"/>, tiré de <paramref name="muzzle"/> : flèche blanche.</summary>
        public void Damaged(uint robotId, Vector3 muzzle) => Remember(robotId, muzzle);

        /// <summary>Mort ou récupération : les flèches blanches disparaissent.</summary>
        public void ClearDamage() => _damage.Clear();

        private void Decay(float deltaSeconds)
        {
            for (int i = _damage.Count - 1; i >= 0; i--)
            {
                DamageSource source = _damage[i];
                source.SecondsLeft -= MathF.Max(0f, deltaSeconds);
                if (source.SecondsLeft <= 0f)
                {
                    _damage.RemoveAt(i);
                }
                else
                {
                    _damage[i] = source;
                }
            }
        }

        private void AddAiming(uint robotId, Vector3 body, float progress, Vector3 cameraPosition, Quaternion cameraRotation, ViewFrustum frustum)
        {
            ThreatArrowKind kind = ScreenProjection.TryProject(cameraPosition, cameraRotation, frustum, body, out _)
                ? ThreatArrowKind.AimingInView
                : ThreatArrowKind.Aiming;
            EdgeArrow arrow = ScreenProjection.ArrowTo(cameraPosition, cameraRotation, frustum, body, _settings.ArrowEdgeMargin);
            _arrows.Add(new ThreatArrow(kind, robotId, arrow, Math.Clamp(progress, 0f, 1f)));
        }

        private void AddDamage(Vector3 cameraPosition, Quaternion cameraRotation, ViewFrustum frustum)
        {
            float duration = MathF.Max(_settings.DamageArrowSeconds, 1e-3f);
            int aiming = _arrows.Count;
            for (int i = 0; i < _damage.Count; i++)
            {
                DamageSource source = _damage[i];
                if (!HasAimingArrow(source.RobotId, aiming)
                    && ScreenProjection.TryArrowTo(cameraPosition, cameraRotation, frustum, source.Position, _settings.ArrowEdgeMargin, out EdgeArrow arrow))
                {
                    _arrows.Add(new ThreatArrow(ThreatArrowKind.Damage, source.RobotId, arrow, Math.Clamp(source.SecondsLeft / duration, 0f, 1f)));
                }
            }
        }

        /// <summary>Un robot qui vise a déjà sa flèche rouge : la blanche du même tireur attend.</summary>
        private bool HasAimingArrow(uint robotId, int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (_arrows[i].RobotId == robotId)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Une flèche blanche par tireur : une rafale la rallume au lieu d'en empiler trois.</summary>
        private void Remember(uint robotId, Vector3 muzzle)
        {
            for (int i = 0; i < _damage.Count; i++)
            {
                if (_damage[i].RobotId == robotId)
                {
                    _damage.RemoveAt(i);
                    break;
                }
            }

            _damage.Add(new DamageSource { RobotId = robotId, Position = muzzle, SecondsLeft = _settings.DamageArrowSeconds });
        }

        private struct DamageSource
        {
            public uint RobotId;
            public Vector3 Position;
            public float SecondsLeft;
        }
    }
}
