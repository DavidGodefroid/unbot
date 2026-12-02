using System.Threading;
using Game.Core.Contracts;
using Game.Core.Robots;

namespace Game.Core.Simulation
{
    /// <summary>État du jeu vu par la présentation (docs/spec.md, section 4, « États de l'application »).</summary>
    public enum GameState
    {
        /// <summary>Scan de l'espace : rien d'autre n'avance.</summary>
        Scanning = 0,

        /// <summary>Combat : groupe présent, attendu ou demandé au serveur.</summary>
        Combat = 1,

        /// <summary>Pause de sécurité : la raison est dans <c>GameSimulation.PauseReason</c>.</summary>
        Paused = 2,

        /// <summary>Récupération après une mort en solo, avant le retour au scan.</summary>
        Recovering = 3,
    }

    /// <summary>Où en est le cycle des groupes pendant le combat (section 2, « Monde permanent »).</summary>
    public enum EncounterPhase
    {
        /// <summary>Pas de cycle en cours : scan ou récupération.</summary>
        None = 0,

        /// <summary>Attente de la réponse de <c>rpc_enter_cell</c>.</summary>
        EnteringCell = 1,

        /// <summary>Attente de la réponse de <c>rpc_request_encounter</c>.</summary>
        Requesting = 2,

        /// <summary>Un groupe est présent.</summary>
        Active = 3,

        /// <summary>Groupe détruit : délai avant le suivant.</summary>
        Intermission = 4,

        /// <summary>Rencontre reçue, mais aucun robot n'a encore trouvé de point d'apparition valide :
        /// le placement est retenté, le joueur est invité à se déplacer.</summary>
        Placing = 5,
    }

    /// <summary>Paramètres de <see cref="GameSimulation"/> qui ne sont pas des réglages d'équilibrage.</summary>
    public sealed class GameSimulationOptions
    {
        /// <summary>Identifiant du joueur local dans les événements des robots.</summary>
        public string LocalPlayerId { get; set; } = "local";

        /// <summary>Cellule H3 courante, ou chaîne vide si la localisation est refusée :
        /// <c>rpc_enter_cell</c> n'est alors pas appelé (docs/rpc.md).</summary>
        public string Cell { get; set; } = string.Empty;

        public DeviceTier DeviceTier { get; set; } = DeviceTier.A;

        /// <summary>Expérience totale du profil au départ.</summary>
        public long TotalXp { get; set; }

        /// <summary>Meilleur score de série du profil au départ.</summary>
        public long BestStreakScore { get; set; }

        /// <summary>
        /// Plafond de pas exécutés par appel à <c>Advance</c>. Une image plus longue que ce plafond
        /// (5 pas = 167 ms) n'est pas rattrapée : le temps en trop est abandonné et le jeu ralentit,
        /// plutôt que d'enchaîner des images toujours plus longues. Borne technique, pas un réglage de jeu.
        /// </summary>
        public int MaxStepsPerAdvance { get; set; } = 5;

        /// <summary>
        /// Délai de garde de chaque appel au backend, en secondes de jeu hors pause (converti en pas de
        /// simulation, au moins un). Un appel resté sans réponse pendant ce temps est abandonné : la
        /// simulation se replie en local (groupe généré sur place, récompense non créditée) et ignore
        /// la réponse si elle arrive plus tard. Une réponse arrivée pendant une pause est lue au
        /// premier pas qui suit la reprise, quelle que soit la durée de la pause. Borne technique,
        /// pas un réglage de jeu.
        /// </summary>
        public double BackendTimeoutSeconds { get; set; } = 10.0;

        /// <summary>
        /// Délai, en secondes de jeu, entre deux tentatives de placement d'une rencontre dont aucun
        /// robot n'a trouvé de point d'apparition valide (pièce trop petite, joueur mal placé). La
        /// même rencontre est gardée : rien n'est redemandé au serveur. Borne technique, pas un réglage de jeu.
        /// </summary>
        public double SpawnRetrySeconds { get; set; } = DefaultSpawnRetrySeconds;

        /// <summary>Valeur par défaut de <see cref="SpawnRetrySeconds"/>, reprise par l'hôte d'escouade.</summary>
        public const double DefaultSpawnRetrySeconds = 2.0;

        /// <summary>
        /// Délai, en secondes de jeu, avant de redemander une rencontre quand le serveur a rendu celle
        /// que la simulation vient de terminer : son résumé, remis au backend, ne lui est pas encore
        /// parvenu (ADR 0005, demande idempotente). Borne technique, pas un réglage de jeu.
        /// </summary>
        public double RedeliveryRetrySeconds { get; set; } = 2.0;

        /// <summary>
        /// Nombre de redemandes après une telle redélivrance, pour un même groupe. Au-delà, ce groupe est
        /// généré localement ; le suivant est de nouveau demandé au serveur. Avec
        /// <see cref="RedeliveryRetrySeconds"/>, l'attente est bornée à 10 s par défaut. Borne technique.
        /// </summary>
        public int RedeliveryRetries { get; set; } = 5;

        /// <summary>Bornes techniques de l'IA des robots ; <c>null</c> pour les valeurs par défaut.</summary>
        public RobotSystemOptions? Robots { get; set; }

        /// <summary>Jeton passé à tous les appels au backend.</summary>
        public CancellationToken CancellationToken { get; set; }
    }
}
