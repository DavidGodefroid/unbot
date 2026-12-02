using System;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;

namespace Game.App
{
    /// <summary>
    /// Backend du build de test de M2 (section 10 : « un Soldat en formes simples ») : chaque
    /// demande de rencontre rend UN Soldat, sans objet ni autre robot, quelle que soit la place.
    /// Aucun appel réseau, aucun score : le résumé de fin de groupe est refusé
    /// (<see cref="BackendErrorCode.Offline"/>), le HUD dit donc « score non enregistré ». Le
    /// générateur local de <c>Game.Core</c> n'est jamais utilisé : il tirerait des Éclaireurs, qui
    /// volent par-dessus un canapé et fausseraient le test humain de couverture.
    /// </summary>
    public sealed class M2TestBackend : IBackend
    {
        /// <summary>Préfixe des identifiants de rencontre, suivi du rang du groupe.</summary>
        public const string EncounterPrefix = "m2-test-";

        private const string NoScore = "build de test M2 : score non enregistré";
        private readonly int _threatLevel;
        private readonly ulong _seed;
        private int _requests;

        /// <param name="threatLevel">Menace des rencontres (celle par défaut sans localisation).</param>
        /// <param name="seed">Graine de base ; chaque rencontre en dérive la sienne.</param>
        public M2TestBackend(int threatLevel, ulong seed)
        {
            _threatLevel = threatLevel;
            _seed = seed;
        }

        /// <summary>Vrai : la simulation demande ses rencontres ici au lieu de les générer.</summary>
        public bool IsOnline => true;

        /// <summary>Rencontres délivrées.</summary>
        public int EncounterRequests => _requests;

        public Task<BackendResult<Encounter>> RequestEncounterAsync(EncounterRequest request, CancellationToken cancellationToken)
        {
            int rank = ++_requests;
            var encounter = new Encounter
            {
                EncounterId = EncounterPrefix + rank.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Seed = Mix(_seed + (ulong)rank),
                ThreatLevel = _threatLevel,
                Wave = rank,
                Robots = new[] { new EncounterRobot { RobotId = 1, Type = RobotType.Soldier } },
                Pickups = Array.Empty<EncounterPickup>(),
                ExpiresAt = DateTimeOffset.MaxValue,
            };
            return Task.FromResult(BackendResult<Encounter>.Success(encounter));
        }

        public Task<BackendResult<EncounterReward>> CompleteEncounterAsync(EncounterSummary summary, CancellationToken cancellationToken) => Refuse<EncounterReward>();

        public Task<BackendResult<PlayerProfile>> GetProfileAsync(CancellationToken cancellationToken) => Refuse<PlayerProfile>();

        public Task<BackendResult<CellInfo>> EnterCellAsync(string cell, CancellationToken cancellationToken) => Refuse<CellInfo>();

        public Task<BackendResult<SquadTicket>> CreateSquadAsync(string cell, CancellationToken cancellationToken) => Refuse<SquadTicket>();

        public Task<BackendResult<SquadTicket>> JoinSquadAsync(string joinToken, CancellationToken cancellationToken) => Refuse<SquadTicket>();

        public Task<BackendResult<LeaderboardPage>> GetLeaderboardAsync(LeaderboardKind kind, string cursor, CancellationToken cancellationToken) => Refuse<LeaderboardPage>();

        private static Task<BackendResult<T>> Refuse<T>()
            where T : class
        {
            return Task.FromResult(BackendResult<T>.Failure(BackendErrorCode.Offline, NoScore));
        }

        /// <summary>SplitMix64 : graines voisines, rencontres sans lien. 63 bits, comme le générateur local.</summary>
        private static ulong Mix(ulong z)
        {
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return (z ^ (z >> 31)) >> 1;
        }
    }
}
