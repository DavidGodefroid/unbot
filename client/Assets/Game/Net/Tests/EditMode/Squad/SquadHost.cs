using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Spawning;
using Game.Net.Match;

namespace Game.Net.Tests.Squad
{
    /// <summary>
    /// Ce que l'hôte de géométrie doit faire en escouade et qu'aucun type du produit ne fait encore
    /// (glue de <c>Game.App</c>, voir le compte rendu de #23) : la simulation des robots de
    /// <c>Game.Core</c> (<see cref="RobotSystem"/>, plusieurs joueurs, choix de cible de l'annexe B)
    /// pilotée par l'état du match. Surface jouable au scan, placement du groupe composé par le
    /// serveur (<see cref="SpawnPlacer"/>, toutes les caméras), poses à chaque pas, tirs des robots en
    /// <c>RobotFireIntent</c>, vie des robots recopiée du serveur, reprise après une migration depuis
    /// le dernier instantané. La simulation tourne dans le repère LOCAL de l'hôte, sur sa géométrie ;
    /// tout ce qui part est converti vers le repère de l'escouade, tout ce qui arrive vers le repère local.
    /// Après une migration, le repère local du nouvel hôte n'est pas celui de l'escouade.
    /// </summary>
    internal sealed class SquadHost
    {
        private readonly BalanceConfig _config;
        private readonly IWorldGeometry _geometry;
        private readonly SquadPhone _phone;
        private readonly SquadTransform _toSquad;
        private readonly List<RobotEvent> _events = new List<RobotEvent>();
        private readonly SeededRandom _random;
        private readonly HashSet<uint> _placed = new HashSet<uint>();
        private uint _scannedWave;

        /// <param name="resumeFrom">Instantané de reprise (migration), null pour un hôte qui commence.</param>
        public SquadHost(BalanceConfig config, SquadBot bot, SquadPhone phone, ulong seed, RobotSnapshotMessage resumeFrom)
        {
            _config = config;
            _geometry = bot.Geometry;
            _toSquad = bot.ToSquad;
            _phone = phone;
            _random = new SeededRandom(seed);
            Robots = new RobotSystem(config.Robots, _events);
            Robots.Prepare(_geometry);
            if (resumeFrom != null && phone.Wave != null)
            {
                Resume(resumeFrom);
            }
        }

        public RobotSystem Robots { get; }

        /// <summary>Robots repris d'un instantané de migration.</summary>
        public int Resumed { get; private set; }

        /// <summary>Écart de lacet (radians) entre l'instantané de migration et la dernière pose interpolée du
        /// même robot, <c>RobotPose.yaw</c> lu en radians comme le dit <c>Contracts/Match.cs</c>, puis lu en degrés.</summary>
        public List<(float Radians, float Degrees)> ResumeYawErrors { get; } = new List<(float, float)>();

        public int FireIntents { get; private set; }

        /// <summary>Pas de simulation de l'hôte (30 par seconde), envoyé dans chaque instantané (ADR 0010, point 7).</summary>
        public uint Tick { get; private set; }

        /// <summary>Position d'un robot de la simulation dans le repère de l'escouade.</summary>
        public Vector3 SquadPosition(Robot robot) => _toSquad.Apply(robot.Position);

        /// <summary>Un pas de l'hôte : phases, simulation des robots, poses et tirs.</summary>
        /// <param name="players">Caméras des joueurs dans le repère local de l'hôte ; la première est la sienne.</param>
        public void Step(float dt, IReadOnlyList<RobotPlayerView> players)
        {
            WaveStateMessage wave = _phone.Wave;
            if (wave == null)
            {
                return;
            }

            if (wave.Phase == MatchPhase.Scanning && _scannedWave != wave.Wave)
            {
                _scannedWave = wave.Wave;
                Robots.Clear();
                _placed.Clear();
                _phone.Transport.Send(new PlacementReportMessage { PlayableAreaM2 = _geometry.PlayableArea });
            }
            else if (wave.Phase == MatchPhase.Encounter)
            {
                Place(wave, players);
            }

            SyncHealth();
            _events.Clear();
            Robots.Tick(dt, _geometry, players, wave.ThreatLevel > 0 ? (int)wave.ThreatLevel : _config.Spawn.ThreatDefaultWithoutLocation, _random); // ADR 0014
            foreach (RobotEvent e in _events.Where(e => e.Kind == RobotEventKind.Fired))
            {
                uint seat = _phone.Transport.SeatOf(e.PlayerId);
                var intent = new RobotFireIntentMessage { RobotId = e.RobotId, TargetSeat = seat, Muzzle = _toSquad.Apply(e.Muzzle), ShotSeq = e.ShotSeq };
                _phone.Transport.Send(intent);
                FireIntents++;
                if (seat == _phone.Seat)
                {
                    _phone.IncomingFire.Enqueue(intent); // le serveur ne renvoie pas le tir à l'hôte
                }
            }

            _phone.Transport.Send(new RobotSnapshotMessage { Tick = ++Tick, Robots = Robots.Robots.Select(SquadPose).ToArray() });
        }

        private RobotPoseData SquadPose(Robot r) => new RobotPoseData
        {
            RobotId = r.Id, Position = _toSquad.Apply(r.Position), Yaw = _toSquad.ApplyYaw(r.Yaw), State = r.State, TargetUserId = r.TargetPlayerId ?? string.Empty, AimProgress = r.AimProgress,
        };

        /// <summary>Place les robots du groupe pas encore placés, autour de toutes les caméras debout.</summary>
        private void Place(WaveStateMessage wave, IReadOnlyList<RobotPlayerView> players)
        {
            var missing = wave.Spawns.Where(s => !_placed.Contains(s.RobotId) && !(_phone.RobotHealth.TryGetValue(s.RobotId, out int h) && h == 0))
                .Select(s => new EncounterRobot { RobotId = s.RobotId, Type = s.Type })
                .Take(System.Math.Max(0, _config.Safety.MaxRobotsOnScreen - Robots.Robots.Count)).ToList(); // plafond de GroupSpawner
            if (missing.Count == 0 || players.Count == 0)
            {
                return;
            }

            var placed = new List<RobotPlacement>();
            SpawnPlacer.Place(_config, missing, players.Select(p => p.CameraPosition).ToList(), _geometry, _random, placed, new List<EncounterRobot>());
            foreach (RobotPlacement p in placed)
            {
                Robots.Spawn(p.RobotId, p.Type, p.Position);
            }

            _placed.UnionWith(missing.Select(m => m.RobotId)); // un robot sans point valide est retiré par le serveur
            _phone.Transport.Send(new PlacementReportMessage
            {
                Robots = placed.Select(p => new RobotPlacementData { RobotId = p.RobotId, Position = _toSquad.Apply(p.Position) }).ToArray(),
            });
        }

        /// <summary>La vie des robots est celle du serveur (section 5) : l'hôte la recopie.</summary>
        private void SyncHealth()
        {
            foreach (Robot robot in Robots.Robots.ToList())
            {
                if (robot.State != RobotState.Destroyed && _phone.RobotHealth.TryGetValue(robot.Id, out int health) && health < robot.Health)
                {
                    Robots.ApplyDamage(robot.Id, robot.Health - health, string.Empty);
                }
            }
        }

        /// <summary>
        /// Reprise après une migration (section 5) : chaque robot vivant repart de sa position dans le
        /// dernier instantané du serveur, avec la vie connue du serveur. <see cref="RobotSystem"/> ne sait
        /// pas restaurer un robot : il repasse par l'Arrivée (1,5 s) et perd état, visée et cible.
        /// </summary>
        private void Resume(RobotSnapshotMessage snapshot)
        {
            Dictionary<uint, RobotType> types = _phone.Wave.Spawns.ToDictionary(s => s.RobotId, s => s.Type);
            var views = new List<RobotView>();
            _phone.Remote.Robots.Sample(double.PositiveInfinity, views);
            foreach (RobotPoseData pose in snapshot.Robots)
            {
                bool alive = !_phone.RobotHealth.TryGetValue(pose.RobotId, out int health) || health > 0;
                if (!alive || pose.State == RobotState.Destroyed || !types.TryGetValue(pose.RobotId, out RobotType type))
                {
                    continue;
                }

                Robots.Spawn(pose.RobotId, type, _toSquad.Inverse().Apply(pose.Position));
                _placed.Add(pose.RobotId);
                Resumed++;
                foreach (RobotView view in views.Where(v => v.Data.RobotId == pose.RobotId))
                {
                    ResumeYawErrors.Add((Gap(pose.Yaw, view.Yaw), Gap(pose.Yaw * (float)System.Math.PI / 180, view.Yaw)));
                }
            }

            SyncHealth();
        }

        private static float Gap(float a, float b) => System.Math.Abs(Interpolation.ToYaw(Interpolation.FromYaw(a - b)));
    }
}
