using Game.Core.Contracts;

namespace Game.AR.Coloc
{
    /// <summary>Pose du code affiché par l'hôte, publiée pendant la colocalisation (section 5,
    /// étape 5). Correspond champ pour champ à <c>ColocSampleMessage</c> du contrat de match.</summary>
    public readonly struct HostCodeSample
    {
        public HostCodeSample(Pose codeInSquad, bool still, ulong serverTimeMs, float qrSideMetres, string fromUserId = null)
        {
            CodeInSquad = codeInSquad;
            Still = still;
            ServerTimeMs = serverTimeMs;
            QrSideMetres = qrSideMetres;
            FromUserId = fromUserId;
        }

        /// <summary>Pose du centre du code dans le repère de l'escouade, c'est-à-dire le repère
        /// du jeu de l'hôte (y = 0 à son sol détecté). <c>qr_position</c>, <c>qr_rotation</c>.</summary>
        public Pose CodeInSquad { get; }

        /// <summary>Vrai si l'hôte est immobile d'après son accéléromètre ET sa pose AR
        /// (ADR 0011, point 4). <c>still</c>.</summary>
        public bool Still { get; }

        /// <summary>Date de l'image AR de l'hôte, à l'horloge du serveur estimée par l'hôte, en
        /// millisecondes ; 0 si l'hôte n'avait pas d'estimation. <c>server_time_ms</c>.</summary>
        public ulong ServerTimeMs { get; }

        /// <summary>Côté du code affiché, zone blanche comprise, en mètres (ADR 0011, point 3).
        /// <c>qr_side_m</c>.</summary>
        public float QrSideMetres { get; }

        /// <summary>Émetteur, rempli par le transport à la réception ; <c>null</c> à l'envoi.
        /// <c>from_user_id</c>.</summary>
        public string FromUserId { get; }
    }

    /// <summary>
    /// Échange de la pose de l'hôte entre les deux téléphones. Le côté AR ne connaît que cette
    /// interface ; <c>Game.Net</c> l'implémente sur le message de match <c>ColocSample</c>
    /// (code 15, hôte vers nouveau joueur via le serveur), et <c>Game.App</c> les relie.
    /// </summary>
    public interface IColocalizationLink
    {
        /// <summary>Hôte : publie la pose courante de son code. Le transport peut en jeter.</summary>
        void SendHostSample(HostCodeSample sample);

        /// <summary>Nouveau joueur : le plus ancien échantillon reçu et pas encore rendu, dans
        /// l'ordre d'arrivée. À appeler jusqu'à ce qu'il rende faux.</summary>
        bool TryReceiveHostSample(out HostCodeSample sample);
    }

    /// <summary>
    /// Estimation de l'horloge du serveur par le transport (ADR 0011, point 4) : <c>Game.Net</c>
    /// l'implémente. Le temps local est celui que <c>Game.App</c> passe aux <c>Tick</c> de la
    /// colocalisation, en secondes.
    /// </summary>
    public interface IServerClock
    {
        /// <summary>Faux tant que le transport n'a pas d'estimation.</summary>
        bool TryLocalToServer(double localSeconds, out ulong serverTimeMs);

        /// <summary>Faux tant que le transport n'a pas d'estimation.</summary>
        bool TryServerToLocal(ulong serverTimeMs, out double localSeconds);
    }

    /// <summary>Hôte courant du match. <c>Game.Net</c> l'implémente d'après <c>SquadRoster</c>
    /// (ADR 0010, siège <c>host_seat</c>).</summary>
    public interface ISquadHost
    {
        /// <summary>Identifiant du joueur hôte ; <c>null</c> ou vide s'il n'est pas connu.</summary>
        string HostUserId { get; }
    }
}
