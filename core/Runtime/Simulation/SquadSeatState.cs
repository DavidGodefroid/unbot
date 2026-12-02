using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <summary>Un siège de l'escouade vu par l'hôte : <c>SquadRoster</c>, statut du serveur
    /// (<c>DownedState</c>, <c>ScoreUpdate</c>) et dernière caméra connue, dans le repère de l'escouade.</summary>
    public readonly struct SquadSeatState
    {
        /// <param name="seat">Siège, de 1 à 4.</param>
        /// <param name="userId">Joueur du siège.</param>
        /// <param name="connected">Drapeau « connecté » de <c>SquadRoster</c>.</param>
        /// <param name="status">Statut du serveur.</param>
        /// <param name="cameraPosition">Caméra, repère de l'escouade.</param>
        /// <param name="health">Vie du dernier <c>ScoreUpdate</c> de ce siège, <c>null</c> si aucun reçu.</param>
        /// <param name="ammoReserveFraction">Part de réserve de l'arme en main, <c>null</c> si inconnue.</param>
        public SquadSeatState(
            uint seat, string userId, bool connected, PlayerStatus status, Vector3 cameraPosition, int? health = null, float? ammoReserveFraction = null)
        {
            Seat = seat;
            UserId = userId;
            Connected = connected;
            Status = status;
            CameraPosition = cameraPosition;
            Health = health;
            AmmoReserveFraction = ammoReserveFraction;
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

        /// <summary>Vie du siège selon le serveur (<c>ScoreUpdate.health</c>), <c>null</c> tant qu'elle est inconnue :
        /// sans elle, l'hôte ne propose pas de trousse pour ce siège.</summary>
        public int? Health { get; }

        /// <summary>Réserve de l'arme en main sur sa réserve maximale (1 pour une arme sans réserve limitée), comme
        /// le serveur la calcule. Le protocole ne transmet pas les munitions des coéquipiers : seul l'hôte connaît
        /// la sienne. <c>null</c> si inconnue : pas de caisse de munitions proposée pour ce siège.</summary>
        public float? AmmoReserveFraction { get; }
    }
}
