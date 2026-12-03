namespace Game.Core.Contracts
{
    // Les valeurs numériques de ces énumérations sont celles de proto/match.proto
    // (docs/spec.md, annexe D). Un test vérifie qu'elles restent alignées.

    /// <summary>Armes du joueur.</summary>
    public enum WeaponId
    {
        Pistol = 0,
        AssaultRifle = 1,
        SniperRifle = 2,
    }

    /// <summary>Types de robots.</summary>
    public enum RobotType
    {
        Scout = 0,
        Soldier = 1,
        Brute = 2,
        Marksman = 3,
    }

    /// <summary>États de la machine à états d'un robot (annexe B).</summary>
    public enum RobotState
    {
        Arriving = 0,
        Advancing = 1,
        InCover = 2,
        Aiming = 3,
        Firing = 4,
        Repositioning = 5,
        Destroyed = 6,
    }

    /// <summary>État d'un joueur.</summary>
    public enum PlayerStatus
    {
        Alive = 0,
        Downed = 1,
        Recovering = 2,
        Paused = 3,
    }

    /// <summary>Objets à ramasser.</summary>
    public enum PickupType
    {
        Medkit = 0,
        AmmoCrate = 1,
        WeaponCrate = 2,
    }

    /// <summary>Phase d'un match d'escouade.</summary>
    public enum MatchPhase
    {
        Lobby = 0,
        Scanning = 1,
        Encounter = 2,
        Intermission = 3,
    }

    /// <summary>Niveau d'appareil (section 4, « Géométrie du monde réel »).</summary>
    public enum DeviceTier
    {
        /// <summary>LiDAR : profondeur et maillage ARKit.</summary>
        A = 0,

        /// <summary>Android avec Depth API.</summary>
        B = 1,

        /// <summary>Sans profondeur : plans extrudés.</summary>
        C = 2,

        /// <summary>Sans ARCore : orientation seule, sans géométrie réelle (ADR 0016).</summary>
        D = 3,
    }
}
