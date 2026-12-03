using System.Collections.Generic;
using Game.Core.Contracts;
using Game.Core.Simulation;

namespace Game.App
{
    /// <content>
    /// L'hôte de géométrie (section 5) : il simule les robots sur sa grille, dans le repère de
    /// l'escouade, et envoie poses, placements et tirs. Il répond aux tirs de ses robots qui le visent
    /// comme un coéquipier : seulement ceux que le serveur a acceptés et lui relaie. Quand le serveur désigne un autre hôte, la simulation s'arrête ; quand
    /// il désigne ce téléphone après une migration, elle reprend depuis <c>HostMigration.last_snapshot</c>
    /// (<c>SquadHostSimulation.Resume</c>, ADR 0014), avec la vie des robots connue du serveur.
    /// </content>
    public sealed partial class SquadSession
    {
        private readonly List<SquadSeatState> _seats = new List<SquadSeatState>();
        private SquadHostSimulation _host;
        private bool _hostChanged;
        private bool _becameHost;
        private bool _hostPending;

        /// <summary>Simulation des robots, si ce téléphone est l'hôte ; sinon <c>null</c>.</summary>
        public SquadHostSimulation HostSimulation => _host;

        public bool IsHost => _host != null;

        /// <summary>Sièges donnés à la simulation des robots au dernier pas de l'hôte, repère de l'escouade.</summary>
        public IReadOnlyList<SquadSeatState> HostSeats => _seats;

        /// <summary>Désigné hôte avant que son repère soit aligné : il ne simule rien (des robots placés dans
        /// un repère faux seraient vus ailleurs par tous) et attend l'alignement, que personne ne peut plus
        /// lui donner tant qu'il est l'hôte. L'écran Escouade lui dit de quitter l'escouade.</summary>
        public bool HostAwaitingFrame => _hostPending;

        /// <summary>Robots repris du dernier instantané à la prise d'hôte.</summary>
        public int Resumed { get; private set; }

        partial void OnHostChanged(string host, bool local)
        {
            _hostChanged = true;
            _becameHost = local;
        }

        /// <summary>Après la réception du pas, pour reprendre depuis la migration la plus récente.</summary>
        partial void TakeHostChange(double now)
        {
            if (!_hostChanged)
            {
                return;
            }

            _hostChanged = false;
            _remote.HostChanged(now);
            _hostPending = _becameHost && _host == null;
            if (!_becameHost)
            {
                _host = null;
            }
        }

        /// <summary>Prise d'hôte, une fois le repère aligné : simulation reprise de la dernière migration.</summary>
        private void StartHost()
        {
            _hostPending = false;
            _host = new SquadHostSimulation(_config, new FrameGeometry(_geometry, _frame), _match.LocalSeat, _seed);
            if (State.Wave == null)
            {
                return;
            }

            _host.ApplyWave(State.Wave);
            foreach (uint pickup in State.GrantedPickups)
            {
                _host.ApplyPickupGranted(new PickupGrantedMessage { PickupId = pickup });
            }

            foreach (KeyValuePair<uint, int> health in State.RobotHealth)
            {
                _host.ApplyRobotDamaged(new RobotDamagedMessage { RobotId = health.Key, Health = health.Value });
            }

            RobotSnapshotMessage snapshot = State.LastMigration?.LastSnapshot;
            Resumed = snapshot == null ? 0 : _host.Resume(snapshot, _seats);
        }

        /// <summary>Messages du serveur que la simulation de l'hôte suit.</summary>
        partial void ToHost(IMatchMessage message)
        {
            if (_host == null)
            {
                return;
            }

            if (message is WaveStateMessage wave)
            {
                _host.ApplyWave(wave);
            }
            else if (message is PickupGrantedMessage granted)
            {
                _host.ApplyPickupGranted(granted);
            }
            else if (message is ServerFrameMessage frame)
            {
                for (int i = 0; i < frame.RobotsDamaged.Count; i++)
                {
                    _host.ApplyRobotDamaged(frame.RobotsDamaged[i]);
                }

                for (int i = 0; i < frame.Kills.Count; i++)
                {
                    _host.ApplyKill(frame.Kills[i]);
                }
            }
        }

        partial void StepHost(float dt, Pose camera)
        {
            if (_hostPending && _frame.State == ColocalizationState.Aligned)
            {
                StartHost();
            }

            UpdateSeats(camera);
            if (_host == null)
            {
                return;
            }

            _host.Step(dt, _seats);
            if (_host.Placement != null)
            {
                _match.Send(_host.Placement);
            }

            // Une copie : le transport garde le message jusqu'à son envoi, la simulation réécrit ses poses.
            IReadOnlyList<RobotPoseData> poses = _host.Poses;
            var robots = new RobotPoseData[poses.Count];
            for (int i = 0; i < robots.Length; i++)
            {
                RobotPoseData p = poses[i];
                robots[i] = new RobotPoseData
                {
                    RobotId = p.RobotId, Position = p.Position, Yaw = p.Yaw, State = p.State, TargetUserId = p.TargetUserId, TargetSeat = p.TargetSeat, AimProgress = p.AimProgress,
                };
            }

            _match.Send(new RobotSnapshotMessage { Tick = _host.Tick, Robots = robots });
            // Un tir qui vise l'hôte lui-même n'est pas répondu ici : le serveur peut le refuser (cadence,
            // cible hors jeu...) et n'attend alors aucun DamageReport. L'hôte y répond comme un coéquipier,
            // quand le serveur le lui relaie dans un ServerFrame après l'avoir accepté.
            for (int i = 0; i < _host.FireIntents.Count; i++)
            {
                _match.Send(_host.FireIntents[i]);
            }
        }

        /// <summary>Sièges vus par les robots et par la proposition d'objets : la caméra de l'hôte (convertie) et
        /// la dernière reçue de chaque coéquipier, avec leur vie et la réserve de l'hôte.</summary>
        private void UpdateSeats(Pose camera)
        {
            _seats.Clear();
            uint local = _match.LocalSeat;
            for (uint seat = 1; seat <= MaxSeats; seat++)
            {
                string user = _match.UserOfSeat(seat);
                bool mine = seat == local;
                if (user.Length == 0 || (!mine && !State.Cameras.ContainsKey(seat)))
                {
                    continue;
                }

                // L'hôte qui ne joue pas (pause, repère perdu) n'est pas visé : statut envoyé, dernière position jouée.
                var position = mine ? (Playing ? _frame.LocalToSquad(camera.Position) : _lastPlayed) : State.Cameras[seat];
                // Vie : dernier ScoreUpdate du siège. Réserve : celle de l'hôte seulement, le protocole ne
                // transmet pas celle des coéquipiers ; sans valeur connue, la simulation ne propose rien.
                int? health = State.Health.TryGetValue(seat, out int points) ? points : (int?)null;
                float? reserve = mine ? ReserveFractionAsServer(Arsenal, Arsenal.Equipped) : (float?)null;
                _seats.Add(new SquadSeatState(seat, user, mine || _match.IsSeatConnected(seat), mine ? SentStatus : State.StatusOf(seat), position, health, reserve));
            }
        }

        partial void AddHostRobots(List<SquadRobotPose> results, ref bool hosted)
        {
            if (_host == null)
            {
                return;
            }

            hosted = true;
            IReadOnlyList<RobotPoseData> poses = _host.Poses;
            for (int i = 0; i < poses.Count; i++)
            {
                RobotPoseData p = poses[i];
                results.Add(new SquadRobotPose(p.RobotId, p.Position, p.Yaw, p.State, p.TargetSeat, p.AimProgress));
            }
        }
    }
}
