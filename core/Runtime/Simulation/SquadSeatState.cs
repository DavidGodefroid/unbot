using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <summary>Un siège de l'escouade vu par l'hôte : <c>SquadRoster</c>, statut du serveur
    /// (<c>DownedState</c>, <c>ScoreUpdate</c>) et dernière caméra connue, dans le repère de l'escouade.</summary>
    public readonly struct SquadSeatState
    {
        public SquadSeatState(uint seat, string userId, bool connected, PlayerStatus status, Vector3 cameraPosition)
        {
            Seat = seat;
            UserId = userId;
            Connected = connected;
            Status = status;
            CameraPosition = cameraPosition;
        }

        /// <summary>Siège, de 1 à 4.</summary>
        public uint Seat { get; }

        public string UserId { get; }

        /// <summary>Drapeau « connecté » de <c>SquadRoster</c> : un siège déconnecté n'est jamais visé.</summary>
        public bool Connected { get; }

        /// <summary>Seul un joueur <see cref="PlayerStatus.Alive"/> est visé (annexe B).</summary>
        public PlayerStatus Status { get; }

        /// <summary>Position de la caméra, repère de l'escouade.</summary>
        public Vector3 CameraPosition { get; }
    }
}
