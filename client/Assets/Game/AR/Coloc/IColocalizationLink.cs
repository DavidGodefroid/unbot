using Game.Core.Contracts;

namespace Game.AR.Coloc
{
    /// <summary>Pose du code affiché par l'hôte, publiée pendant la colocalisation (section 5,
    /// étape 5). Correspond à <c>ColocSampleMessage</c> du contrat de match.</summary>
    public readonly struct HostCodeSample
    {
        public HostCodeSample(Pose codeInSquad, bool still, ulong serverTimeMs)
        {
            CodeInSquad = codeInSquad;
            Still = still;
            ServerTimeMs = serverTimeMs;
        }

        /// <summary>Pose du centre du code dans le repère de l'escouade, c'est-à-dire le repère
        /// du jeu de l'hôte (y = 0 à son sol détecté).</summary>
        public Pose CodeInSquad { get; }

        /// <summary>Vrai si l'accéléromètre de l'hôte le dit immobile.</summary>
        public bool Still { get; }

        /// <summary>Heure du serveur à l'envoi, en millisecondes, remplie par le transport ;
        /// 0 si inconnue. Informative : l'appariement se fait à la réception.</summary>
        public ulong ServerTimeMs { get; }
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

        /// <summary>Nouveau joueur : le plus récent échantillon de l'hôte reçu depuis l'appel
        /// précédent. Faux si aucun n'est arrivé entre-temps.</summary>
        bool TryReceiveHostSample(out HostCodeSample sample);
    }
}
