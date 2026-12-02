using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <summary>Événements de jeu émis par <see cref="GameSimulation"/>. Chaque valeur dit quels
    /// champs de <see cref="GameEvent"/> elle renseigne ; les autres valent zéro.</summary>
    public enum GameEventKind
    {
        /// <summary>15 s de scan sans assez de sol : « bougez lentement le téléphone… » (annexe A).</summary>
        ScanHint = 0,

        /// <summary>Scan terminé, le combat commence.</summary>
        ScanCompleted = 1,

        /// <summary>Pause de sécurité. <c>Detail</c> : <see cref="PauseReason"/>.</summary>
        Paused = 2,

        /// <summary>Reprise manuelle.</summary>
        Resumed = 3,

        /// <summary>Un groupe arrive. <c>Id</c> : rang du groupe ; <c>Amount</c> : robots placés ;
        /// <c>Detail</c> : robots non placés ; <c>Flag</c> : rencontre créditée par le serveur.</summary>
        GroupStarted = 4,

        /// <summary>Fin d'un groupe. <c>Id</c> : rang ; <c>Amount</c> : robots détruits ;
        /// <c>Flag</c> : vrai si tous les robots placés ont été détruits.</summary>
        GroupEnded = 5,

        /// <summary>Fin de l'effet de largage. <c>Id</c> : robot.</summary>
        RobotArrived = 6,

        /// <summary>Tir du joueur. <c>Weapon</c> ; <c>Position</c> : origine ; <c>Direction</c> ;
        /// <c>Value</c> : distance de l'impact ; <c>Detail</c> : <c>ShotHitKind</c> ; <c>Id</c> : robot
        /// touché ; <c>Flag</c> : point faible.</summary>
        PlayerShot = 7,

        /// <summary>Robot touché. <c>Id</c> ; <c>Weapon</c> ; <c>Amount</c> : dégâts retirés ;
        /// <c>Detail</c> : vie restante ; <c>Flag</c> : point faible ; <c>Position</c> : impact.</summary>
        RobotHit = 8,

        /// <summary>Robot détruit. <c>Id</c> ; <c>Weapon</c> ; <c>Amount</c> : points marqués,
        /// multiplicateur compris ; <c>Detail</c> : <see cref="RobotType"/> ; <c>Flag</c> : point
        /// faible ; <c>Position</c> : position du robot.</summary>
        RobotDestroyed = 9,

        /// <summary>Un robot commence à viser : laser et signal sonore. <c>Id</c> ; <c>Position</c> : canon.</summary>
        RobotAimStarted = 10,

        /// <summary>Visée abandonnée. <c>Id</c> ; <c>Detail</c> : <c>RobotAimInterruption</c>.</summary>
        RobotAimInterrupted = 11,

        /// <summary>Tir d'un robot. <c>Id</c> ; <c>Amount</c> : dégâts du tir ; <c>Detail</c> :
        /// <see cref="RobotShotOutcome"/> ; <c>Flag</c> : le joueur perd de la vie ; <c>Position</c> :
        /// canon ; <c>Direction</c> : du canon vers la caméra.</summary>
        RobotShot = 12,

        /// <summary>Dégât reçu. <c>Id</c> : robot ; <c>Amount</c> : dégâts ; <c>Detail</c> : vie
        /// restante ; <c>Position</c> : canon ; <c>Direction</c> : de la caméra vers le tireur.</summary>
        PlayerDamaged = 13,

        /// <summary>Trousse de soin utilisée. <c>Id</c> : objet ; <c>Amount</c> : vie rendue ;
        /// <c>Detail</c> : vie après le soin.</summary>
        PlayerHealed = 14,

        /// <summary>Objet apparu. <c>Id</c> ; <c>Detail</c> : <see cref="PickupType"/> ; <c>Position</c> ;
        /// <c>Flag</c> et <c>Weapon</c> : arme d'une caisse d'arme.</summary>
        PickupSpawned = 15,

        /// <summary>Objet disparu sans être ramassé. Mêmes champs que <see cref="PickupSpawned"/>.</summary>
        PickupDespawned = 16,

        /// <summary>Objet ramassé. Mêmes champs que <see cref="PickupSpawned"/>, plus <c>Amount</c> :
        /// munitions prêtées avec l'arme.</summary>
        PickupCollected = 17,

        /// <summary>Niveau atteint. <c>Amount</c> : le niveau.</summary>
        LevelUp = 18,

        /// <summary>Arme débloquée par le niveau. <c>Weapon</c>.</summary>
        WeaponUnlocked = 19,

        /// <summary>Mort du joueur. <c>Amount</c> : score affiché de la série qui finit ; <c>Detail</c> :
        /// sa part PRÉDITE comme enregistrée (tous deux plafonnés à <see cref="int.MaxValue"/> ; valeurs
        /// exactes dans <c>GameSimulation.LastStreakScore</c> et <c>PredictedLastStreakRecordedScore</c> ;
        /// la part confirmée par le serveur est <c>LastStreakRecordedScore</c>, qui suit les récompenses) ;
        /// <c>Flag</c> : vrai si tout ou partie du score ne sera PAS enregistré (série jouée hors connexion).</summary>
        PlayerDied = 20,

        /// <summary>Fin de la récupération : retour au scan.</summary>
        PlayerRecovered = 21,

        /// <summary>Rappel de pause après un temps de jeu continu (section 7). <c>Amount</c> : minutes jouées.</summary>
        BreakReminder = 22,

        /// <summary>Réponse du serveur à un résumé de rencontre. <c>Flag</c> : accepté. Accepté :
        /// <c>Amount</c> : points crédités, <c>Detail</c> : niveau. Refusé : <c>Detail</c> :
        /// <see cref="BackendErrorCode"/>, la progression prédite pour cette rencontre est retirée ;
        /// sauf <c>Offline</c> (serveur injoignable ou muet) : elle est gardée, non confirmée, jusqu'à
        /// la prochaine récompense reçue.</summary>
        RewardReceived = 23,

        /// <summary>Le serveur n'a pas fourni de rencontre : groupe généré localement. Son score reste
        /// affiché mais n'est pas enregistré, et il ne rapporte aucune expérience.
        /// <c>Detail</c> : <see cref="BackendErrorCode"/>.</summary>
        PlayingOffline = 24,

        /// <summary>Aucun robot de la rencontre n'a de point d'apparition valide : « espace insuffisant,
        /// déplacez-vous ». Émis une fois par rencontre ; le placement est retenté jusqu'à ce qu'un
        /// robot apparaisse. <c>Id</c> : rang du groupe ; <c>Amount</c> : robots à placer.</summary>
        NoRoomToSpawn = 25,

        /// <summary>Le backend a rendu un succès mal formé, refusé avant usage (ADR 0006).
        /// <c>Detail</c> : 0 pour une rencontre (traitée comme une erreur : groupe local, suivi de
        /// <see cref="PlayingOffline"/>), 1 pour une récompense (ignorée : la prédiction de la rencontre
        /// reste non confirmée jusqu'à la récompense suivante).</summary>
        InvalidBackendResponse = 26,
    }

    /// <summary>Issue du tir d'un robot.</summary>
    public enum RobotShotOutcome
    {
        /// <summary>Ligne dégagée et cible à portée : le joueur perd de la vie s'il est debout.</summary>
        Hit = 0,

        /// <summary>La géométrie réelle coupe la ligne entre le canon et la caméra.</summary>
        Blocked = 1,

        /// <summary>Ligne dégagée, mais cible au-delà de la portée de l'arme.</summary>
        OutOfRange = 2,
    }

    /// <summary>Un événement de jeu, pour la présentation et le réseau. Voir <see cref="GameEventKind"/>
    /// pour le sens des champs.</summary>
    public readonly struct GameEvent
    {
        internal GameEvent(
            GameEventKind kind,
            uint step,
            uint id = 0,
            int amount = 0,
            int detail = 0,
            bool flag = false,
            WeaponId weapon = default,
            Vector3 position = default,
            Vector3 direction = default,
            float value = 0f)
        {
            Kind = kind;
            Step = step;
            Id = id;
            Amount = amount;
            Detail = detail;
            Flag = flag;
            Weapon = weapon;
            Position = position;
            Direction = direction;
            Value = value;
        }

        public GameEventKind Kind { get; }

        /// <summary>Numéro du pas de simulation qui a émis l'événement, à partir de 1.</summary>
        public uint Step { get; }

        public uint Id { get; }

        public int Amount { get; }

        public int Detail { get; }

        public bool Flag { get; }

        public WeaponId Weapon { get; }

        public Vector3 Position { get; }

        public Vector3 Direction { get; }

        public float Value { get; }

        public override string ToString()
        {
            return $"{Step}:{Kind} #{Id} {Amount} {Detail} {Flag} {Weapon} {Position} {Direction} {Value}";
        }

        internal void AddTo(ref StateHash hash)
        {
            hash.Add((int)Kind);
            hash.Add(Step);
            hash.Add(Id);
            hash.Add(Amount);
            hash.Add(Detail);
            hash.Add(Flag);
            hash.Add((int)Weapon);
            hash.Add(Position);
            hash.Add(Direction);
            hash.Add(Value);
        }
    }
}
