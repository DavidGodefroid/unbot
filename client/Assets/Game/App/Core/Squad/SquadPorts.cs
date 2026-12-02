using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.App
{
    /// <summary>
    /// Le transport de match vu par la session d'escouade : <c>Game.Net.Match.MatchTransport</c>, par
    /// l'adaptateur <c>MatchTransportSquadMatch</c>. Défini ici pour que la logique se teste hors Unity
    /// contre un faux transport. Un seul thread : celui de la simulation.
    /// </summary>
    public interface ISquadMatch : IMatchTransport
    {
        /// <summary>Siège du joueur local (1 à 4), 0 tant qu'aucun <c>SquadRoster</c> ne l'a donné.</summary>
        uint LocalSeat { get; }

        bool IsLocalHost { get; }

        /// <summary>Joueur d'un siège, vide s'il est libre.</summary>
        string UserOfSeat(uint seat);

        /// <summary>Drapeau <c>connected</c> du dernier <c>SquadRoster</c> (ADR 0014).</summary>
        bool IsSeatConnected(uint seat);

        /// <summary>Envoie ce qui est dû et lève <see cref="HostChanged"/>.</summary>
        void Update();

        /// <summary>(hôte, local) : levé par <see cref="Update"/>, une fois par changement.</summary>
        event Action<string, bool> HostChanged;
    }

    /// <summary>Un robot reçu de l'hôte, interpolé, dans le repère de l'escouade.</summary>
    public readonly struct SquadRobotPose
    {
        public SquadRobotPose(uint robotId, Vector3 position, float yaw, RobotState state, uint targetSeat, float aimProgress)
        {
            RobotId = robotId;
            Position = position;
            Yaw = yaw;
            State = state;
            TargetSeat = targetSeat;
            AimProgress = aimProgress;
        }

        public uint RobotId { get; }

        public Vector3 Position { get; }

        /// <summary>Lacet autour de Y, en radians (ADR 0014).</summary>
        public float Yaw { get; }

        public RobotState State { get; }

        public uint TargetSeat { get; }

        /// <summary>Avancement de la visée, de 0 à 1.</summary>
        public float AimProgress { get; }
    }

    /// <summary>Interpolation des robots et des coéquipiers (<c>Game.Net.Match.RemoteEntities</c>, 150 ms
    /// de retard, section 5), par l'adaptateur <c>RemoteEntitiesSquadRemote</c>.</summary>
    public interface ISquadRemote
    {
        void Receive(IMatchMessage message, double localSeconds);

        /// <summary>Nouvel hôte : l'horloge des robots repart (<c>RobotInterpolator.HostChanged</c>).</summary>
        void HostChanged(double localSeconds);

        /// <summary>Robots à l'instant de rendu ; rend leur nombre, ajoutés à <paramref name="results"/>.</summary>
        int SampleRobots(double localSeconds, List<SquadRobotPose> results);

        /// <summary>Position de la caméra d'un coéquipier, repère de l'escouade.</summary>
        bool TrySampleTeammate(uint seat, double localSeconds, out Vector3 position);
    }
}
