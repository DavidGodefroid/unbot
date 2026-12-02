using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.App
{
    /// <summary>
    /// L'état du match vu par un téléphone (section 5 : le serveur détient la vérité sur la vie, les
    /// kills et la relève) : groupe en cours, vie des robots, statut et vie de chaque siège, dernière
    /// caméra connue des coéquipiers, tirs de robots qui visent le joueur local, dernière migration.
    /// Repris du banc de #23 (<c>SquadPhone.Handle</c>). Rien n'y est converti de repère.
    /// </summary>
    public sealed class SquadMatchState
    {
        public WaveStateMessage Wave { get; private set; }

        /// <summary>Vie de chaque robot du groupe d'après le serveur ; 0 : détruit.</summary>
        public Dictionary<uint, int> RobotHealth { get; } = new Dictionary<uint, int>();

        /// <summary>Statut de chaque siège (<c>DownedState</c>) ; absent : en vie.</summary>
        public Dictionary<uint, PlayerStatus> Status { get; } = new Dictionary<uint, PlayerStatus>();

        /// <summary>Vie de chaque siège (<c>ScoreUpdate.health</c>).</summary>
        public Dictionary<uint, int> Health { get; } = new Dictionary<uint, int>();

        /// <summary>Dernière caméra reçue de chaque coéquipier, repère de l'escouade.</summary>
        public Dictionary<uint, Vector3> Cameras { get; } = new Dictionary<uint, Vector3>();

        /// <summary>Tirs de robots qui visent le joueur local, en attente de son <c>DamageReport</c>.</summary>
        public Queue<RobotFireIntentMessage> IncomingFire { get; } = new Queue<RobotFireIntentMessage>();

        /// <summary>Compte à rebours et relève du dernier <c>DownedState</c> de chaque siège.</summary>
        public Dictionary<uint, DownedStateMessage> Downed { get; } = new Dictionary<uint, DownedStateMessage>();

        public HostMigrationMessage LastMigration { get; private set; }

        /// <summary>Pseudonyme de chaque siège du dernier <c>SquadRoster</c> (ADR 0015), vide sans pseudonyme.</summary>
        public Dictionary<uint, string> Names { get; } = new Dictionary<uint, string>();

        /// <summary>Dernier <c>ScoreUpdate</c> de chaque siège : série et multiplicateur.</summary>
        public Dictionary<uint, ScoreUpdateMessage> Scores { get; } = new Dictionary<uint, ScoreUpdateMessage>();

        /// <summary>Objets du groupe déjà donnés (<c>PickupGranted</c>) : le serveur les retire sans renvoyer
        /// <c>WaveState</c>. Oubliés au groupe suivant.</summary>
        public HashSet<uint> GrantedPickups { get; } = new HashSet<uint>();

        /// <summary><c>PickupGranted</c> reçus, en attente de la session (effet sur l'arsenal, retour sonore).</summary>
        public Queue<PickupGrantedMessage> NewGrants { get; } = new Queue<PickupGrantedMessage>();

        /// <summary>Pseudonyme du siège, vide s'il n'en a pas ou s'il est inconnu.</summary>
        public string NameOf(uint seat) => Names.TryGetValue(seat, out string name) ? name : string.Empty;

        /// <summary>Kills du dernier message reçu, pour l'affichage (destruction, points).</summary>
        public List<KillConfirmedMessage> NewKills { get; } = new List<KillConfirmedMessage>();

        /// <summary>Vie du siège ; <paramref name="fallback"/> tant qu'aucun <c>ScoreUpdate</c> n'est venu.</summary>
        public int HealthOf(uint seat, int fallback) => Health.TryGetValue(seat, out int health) ? health : fallback;

        public PlayerStatus StatusOf(uint seat) => Status.TryGetValue(seat, out PlayerStatus status) ? status : PlayerStatus.Alive;

        /// <summary>Un message reçu du transport.</summary>
        /// <param name="localSeat">Siège du joueur local : seuls les tirs qui le visent sont gardés.</param>
        public void Handle(IMatchMessage message, uint localSeat)
        {
            switch (message ?? throw new ArgumentNullException(nameof(message)))
            {
                case WaveStateMessage wave:
                    if (Wave == null || wave.Wave != Wave.Wave)
                    {
                        RobotHealth.Clear(); // nouveau groupe : mêmes identifiants de robots
                        GrantedPickups.Clear(); // et d'objets
                    }

                    Wave = wave;
                    break;
                case PickupGrantedMessage granted:
                    GrantedPickups.Add(granted.PickupId);
                    NewGrants.Enqueue(granted);
                    break;
                case HostMigrationMessage migration:
                    LastMigration = migration;
                    break;
                case SquadRosterMessage roster:
                    Names.Clear();
                    foreach (SeatAssignmentData seat in roster.Seats)
                    {
                        Names[seat.Seat] = seat.DisplayName ?? string.Empty;
                    }

                    break;
                case ServerFrameMessage frame:
                    Handle(frame, localSeat);
                    break;
            }
        }

        /// <summary>Tir d'un robot qui vise le joueur local, venu de sa propre simulation d'hôte :
        /// le serveur ne le lui renvoie pas (section 5).</summary>
        public void AddOwnFire(RobotFireIntentMessage intent) => IncomingFire.Enqueue(intent ?? throw new ArgumentNullException(nameof(intent)));

        private void Handle(ServerFrameMessage frame, uint localSeat)
        {
            NewKills.Clear();
            for (int i = 0; i < frame.Players.Count; i++)
            {
                PlayerStateMessage player = frame.Players[i];
                if (player.Seat != 0)
                {
                    Cameras[player.Seat] = player.Position;
                }
            }

            for (int i = 0; i < frame.FireIntents.Count; i++)
            {
                RobotFireIntentMessage fire = frame.FireIntents[i];
                if (localSeat != 0 && fire.TargetSeat == localSeat)
                {
                    IncomingFire.Enqueue(fire);
                }
            }

            for (int i = 0; i < frame.RobotsDamaged.Count; i++)
            {
                RobotHealth[frame.RobotsDamaged[i].RobotId] = Math.Max(0, frame.RobotsDamaged[i].Health);
            }

            for (int i = 0; i < frame.Kills.Count; i++)
            {
                RobotHealth[frame.Kills[i].RobotId] = 0;
                NewKills.Add(frame.Kills[i]);
            }

            for (int i = 0; i < frame.Downed.Count; i++)
            {
                DownedStateMessage downed = frame.Downed[i];
                Downed[downed.Seat] = downed;
                Status[downed.Seat] = downed.ReviveProgress >= 1 ? PlayerStatus.Alive
                    : downed.RemainingMs > 0 ? PlayerStatus.Downed : PlayerStatus.Recovering;
            }

            for (int i = 0; i < frame.Scores.Count; i++)
            {
                ScoreUpdateMessage score = frame.Scores[i];
                Health[score.Seat] = score.Health;
                Scores[score.Seat] = score;
                if (score.Health > 0 && StatusOf(score.Seat) == PlayerStatus.Recovering)
                {
                    Status[score.Seat] = PlayerStatus.Alive; // fin de la récupération : vie pleine
                }
            }
        }
    }
}
