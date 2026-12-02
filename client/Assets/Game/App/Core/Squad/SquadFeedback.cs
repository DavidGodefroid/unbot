using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Presentation;

namespace Game.App
{
    /// <summary>
    /// Flèches de menace, sons et haptique des tirs reçus en escouade (annexe C ; section 7, accessibilité),
    /// par le même <see cref="FeedbackRouter"/> et les mêmes <see cref="ThreatIndicators"/> qu'en solo, donc
    /// les mêmes règles : tir de robot réduit sur haut-parleur (ADR 0009), fort au dégât, double impulsion à
    /// la mort, chaque son de visée doublé d'une flèche rouge du même robot. Ce qui est propre à l'escouade :
    /// seuls les robots qui visent le joueur local (<c>target_seat</c>) ont leur son et leur flèche ; le dégât
    /// vient du serveur (la vie baisse dans <c>ScoreUpdate</c>), sa flèche blanche part du canon du dernier
    /// tir reçu non bloqué ; la « mort » est la mise à terre ; un joueur qui ne joue pas (pause, repère non
    /// aligné) n'a aucune visée en cours et ses flèches ne s'effacent pas. Le reste suit le solo : tirs du
    /// joueur et impacts, rechargement, destruction, ramassage et soin, relève. Après chaque pas de la session ;
    /// aucune allocation une fois les robots du groupe vus.
    /// </summary>
    public sealed class SquadFeedback
    {
        private readonly BalanceConfig _config;
        private readonly SquadSession _session;
        private readonly ThreatIndicators _threats;
        private readonly FeedbackRouter _router;
        private readonly List<AimingThreat> _aiming = new List<AimingThreat>();
        private readonly Dictionary<uint, bool> _aimingAtMe = new Dictionary<uint, bool>();
        private readonly Dictionary<uint, bool> _alive = new Dictionary<uint, bool>();
        private int _health = -1;
        private PlayerStatus _status = PlayerStatus.Alive;
        private bool _hit;
        private uint _hitRobot;
        private System.Numerics.Vector3 _hitMuzzle;

        public SquadFeedback(BalanceConfig config, SquadSession session, ThreatIndicators threats, FeedbackRouter router)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _threats = threats ?? throw new ArgumentNullException(nameof(threats));
            _router = router ?? throw new ArgumentNullException(nameof(router));
        }

        /// <summary>Après un pas de la session.</summary>
        /// <param name="dt">Durée du pas, en secondes.</param>
        /// <param name="camera">Pose de la caméra, repère local (celui de la session).</param>
        /// <param name="frustum">Ouverture de la caméra.</param>
        public void Step(float dt, Pose camera, ViewFrustum frustum)
        {
            bool playing = _session.Playing;
            _router.ObservePause(!playing);
            IReadOnlyList<SquadIncomingShot> shots = _session.IncomingShots;
            for (int i = 0; i < shots.Count; i++)
            {
                SquadIncomingShot shot = shots[i];
                _router.Route(new FeedbackEvent(GameEventKind.RobotShot, shot.RobotId, position: shot.Muzzle, robot: TypeOf(shot.RobotId)));
                if (!shot.Blocked)
                {
                    (_hit, _hitRobot, _hitMuzzle) = (true, shot.RobotId, shot.Muzzle);
                }
            }

            Observe();
            Own(camera);
            bool live = playing && _status == PlayerStatus.Alive; // sinon ObservePause ou la mise à terre ont tout coupé
            _aiming.Clear();
            IReadOnlyList<SquadRobotView> robots = _session.Robots;
            for (int i = 0; i < robots.Count; i++)
            {
                SquadRobotView robot = robots[i];
                SquadRobotPose pose = robot.Pose;
                RobotConfig config = _config.Robots[robot.Type];
                bool aiming = live && robot.Health != 0 && pose.State == RobotState.Aiming
                    && pose.TargetSeat != 0 && pose.TargetSeat == _session.LocalSeat;
                bool was = _aimingAtMe.TryGetValue(pose.RobotId, out bool known) && known;
                bool alive = robot.Health != 0 && pose.State != RobotState.Destroyed;
                if (!alive && _alive.TryGetValue(pose.RobotId, out bool wasAlive) && wasAlive)
                {
                    // Coupe aussi sa visée en cours (FeedbackRouter).
                    _router.Route(new FeedbackEvent(GameEventKind.RobotDestroyed, pose.RobotId, position: RobotBody.CenterOf(config, pose.Position), robot: robot.Type));
                }

                _alive[pose.RobotId] = alive;
                if (aiming)
                {
                    _aiming.Add(new AimingThreat(pose.RobotId, RobotBody.CenterOf(config, pose.Position), pose.AimProgress));
                }

                if (aiming && !was)
                {
                    _router.Route(new FeedbackEvent(GameEventKind.RobotAimStarted, pose.RobotId, position: RobotBody.MuzzleOf(config, pose.Position), robot: robot.Type));
                }
                else if (!aiming && was && live && alive && pose.State != RobotState.Firing)
                {
                    // Le tir clôt la visée (RobotShot) ; sinon elle est interrompue.
                    _router.Route(new FeedbackEvent(GameEventKind.RobotAimInterrupted, pose.RobotId, position: RobotBody.MuzzleOf(config, pose.Position), robot: robot.Type));
                }

                _aimingAtMe[pose.RobotId] = aiming;
            }

            _threats.Update(_aiming, camera.Position, camera.Rotation, frustum, playing ? dt : 0f);
        }

        /// <summary>Vie et statut d'après le serveur : dégât reçu, mise à terre, retour en jeu.</summary>
        private void Observe()
        {
            int health = _session.Health;
            PlayerStatus status = _session.OwnStatus;
            if (_health >= 0 && health < _health)
            {
                _router.Route(new FeedbackEvent(GameEventKind.PlayerDamaged, _hitRobot, position: _hitMuzzle));
                if (_hit)
                {
                    _threats.Damaged(_hitRobot, _hitMuzzle);
                }

                _hit = false;
            }

            if (status == PlayerStatus.Downed && _status != PlayerStatus.Downed)
            {
                _router.Route(new FeedbackEvent(GameEventKind.PlayerDied));
                _threats.ClearDamage();
            }
            else if (status == PlayerStatus.Alive && _status != PlayerStatus.Alive)
            {
                _threats.ClearDamage();
                if (_status == PlayerStatus.Downed)
                {
                    _router.Revived(); // relevé par un coéquipier
                }
            }

            (_health, _status) = (health, status);
        }

        /// <summary>Tir du joueur (direction dispersée de la balle, comme en solo) et impact, rechargement,
        /// objets donnés à ce joueur.</summary>
        private void Own(Pose camera)
        {
            if (_session.LastShot is ShotResult shot)
            {
                _router.Route(new FeedbackEvent(GameEventKind.PlayerShot, shot.RobotId, (int)shot.Kind, _session.Arsenal.Equipped, camera.Position, _session.LastShotDirection, shot.Distance));
                if (shot.Kind == ShotHitKind.Robot)
                {
                    _router.Route(new FeedbackEvent(GameEventKind.RobotHit, shot.RobotId, position: shot.Point, robot: TypeOf(shot.RobotId), flag: shot.WeakPoint));
                }
            }

            _router.ObserveReload(_session.Arsenal.IsReloading);
            IReadOnlyList<Game.Core.Spawning.PickupEvent> collected = _session.Collected;
            for (int i = 0; i < collected.Count; i++)
            {
                _router.Route(new FeedbackEvent(GameEventKind.PickupCollected, collected[i].PickupId, position: collected[i].Position));
                if (collected[i].Type == PickupType.Medkit)
                {
                    _router.Route(new FeedbackEvent(GameEventKind.PlayerHealed, collected[i].PickupId));
                }
            }
        }

        private RobotType? TypeOf(uint robotId)
        {
            IReadOnlyList<SquadRobotView> robots = _session.Robots;
            for (int i = 0; i < robots.Count; i++)
            {
                if (robots[i].Pose.RobotId == robotId)
                {
                    return robots[i].Type;
                }
            }

            return null;
        }
    }
}
