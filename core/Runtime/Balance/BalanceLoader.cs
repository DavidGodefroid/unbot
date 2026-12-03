using System;
using System.Collections.Generic;
using System.IO;

namespace Game.Core.Balance
{
    /// <summary>Erreur de chargement d'un fichier de réglage : nomme le fichier et, s'il y a lieu, la clé.</summary>
    public sealed class BalanceConfigException : Exception
    {
        internal BalanceConfigException(string file, string? key, string message, Exception? inner)
            : base(message, inner)
        {
            File = file;
            Key = key;
        }

        /// <summary>Nom du fichier en cause, par exemple <c>weapons.json</c>.</summary>
        public string File { get; }

        /// <summary>Chemin de la clé en cause (<c>weapons.PISTOL.damage</c>), ou <c>null</c> si le fichier entier est illisible.</summary>
        public string? Key { get; }
    }

    /// <summary>Les sept fichiers de <c>balance/</c>, immuables après chargement (docs/spec.md, annexe D).</summary>
    public sealed class BalanceConfig
    {
        internal BalanceConfig(Func<string, BalanceNode> open)
        {
            Player = new PlayerConfig(open(BalanceLoader.PlayerFile));
            Weapons = new WeaponsConfig(open(BalanceLoader.WeaponsFile));
            Robots = new RobotsConfig(open(BalanceLoader.RobotsFile));
            Spawn = new SpawnConfig(open(BalanceLoader.SpawnFile));
            Pickups = new PickupsConfig(open(BalanceLoader.PickupsFile));
            Progression = new ProgressionConfig(open(BalanceLoader.ProgressionFile));
            Safety = new SafetyConfig(open(BalanceLoader.SafetyFile));
        }

        private BalanceConfig(BalanceConfig other, TierDConfig tierD)
        {
            Player = other.Player;
            Weapons = other.Weapons;
            Robots = other.Robots;
            Spawn = other.Spawn;
            Pickups = other.Pickups;
            Progression = other.Progression;
            Safety = other.Safety;
            TierD = tierD;
        }

        public PlayerConfig Player { get; }

        public WeaponsConfig Weapons { get; }

        public RobotsConfig Robots { get; }

        public SpawnConfig Spawn { get; }

        public PickupsConfig Pickups { get; }

        public ProgressionConfig Progression { get; }

        public SafetyConfig Safety { get; }

        /// <summary>Réglages du niveau D (<c>tier_d.json</c>, ADR 0016), ou <c>null</c> s'ils n'ont pas été
        /// joints par <see cref="WithTierD"/>. Ils ne servent qu'à une simulation de niveau D.</summary>
        public TierDConfig? TierD { get; }

        /// <summary>Copie de ces réglages, à laquelle s'ajoutent ceux du niveau D. Les sept fichiers sont partagés.</summary>
        public BalanceConfig WithTierD(TierDConfig tierD)
        {
            return new BalanceConfig(this, tierD ?? throw new ArgumentNullException(nameof(tierD)));
        }
    }

    /// <summary>
    /// Charge <see cref="BalanceConfig"/>. Le chargeur ne lit pas le disque lui-même : l'appelant
    /// fournit le texte de chaque fichier (Unity et .NET n'y accèdent pas de la même façon).
    /// </summary>
    public static class BalanceLoader
    {
        public const string PlayerFile = "player.json";
        public const string WeaponsFile = "weapons.json";
        public const string RobotsFile = "robots.json";
        public const string SpawnFile = "spawn.json";
        public const string PickupsFile = "pickups.json";
        public const string ProgressionFile = "progression.json";
        public const string SafetyFile = "safety.json";

        /// <summary>Réglages du niveau D (ADR 0016). Hors de <see cref="FileNames"/> : chargé seulement par <see cref="LoadTierD"/>.</summary>
        public const string TierDFile = "tier_d.json";

        /// <summary>Noms des fichiers demandés à <c>readFile</c>.</summary>
        public static IReadOnlyList<string> FileNames { get; } = Array.AsReadOnly(new[]
        {
            PlayerFile, WeaponsFile, RobotsFile, SpawnFile, PickupsFile, ProgressionFile, SafetyFile,
        });

        /// <summary>
        /// Charge les sept fichiers. <paramref name="readFile"/> reçoit un nom de fichier
        /// (<c>player.json</c>, …) et rend son texte JSON.
        /// </summary>
        /// <exception cref="BalanceConfigException">JSON mal formé, clé manquante ou de mauvais type.</exception>
        public static BalanceConfig Load(Func<string, string> readFile)
        {
            if (readFile == null)
            {
                throw new ArgumentNullException(nameof(readFile));
            }

            return new BalanceConfig(file => BalanceNode.Parse(file, readFile(file)));
        }

        /// <summary>Surcharge pratique pour .NET (tests, outils) : lit les fichiers d'un dossier.</summary>
        public static BalanceConfig LoadFromDirectory(string directory)
        {
            if (directory == null)
            {
                throw new ArgumentNullException(nameof(directory));
            }

            return Load(file => File.ReadAllText(Path.Combine(directory, file)));
        }

        /// <summary>
        /// Charge <c>tier_d.json</c>, avec les mêmes règles que les sept autres fichiers.
        /// <paramref name="readFile"/> ne reçoit que <see cref="TierDFile"/>.
        /// </summary>
        /// <exception cref="BalanceConfigException">JSON mal formé, clé manquante ou de mauvais type.</exception>
        public static TierDConfig LoadTierD(Func<string, string> readFile)
        {
            if (readFile == null)
            {
                throw new ArgumentNullException(nameof(readFile));
            }

            return new TierDConfig(BalanceNode.Parse(TierDFile, readFile(TierDFile)));
        }

        /// <summary>Surcharge pratique pour .NET (tests, outils) : lit <c>tier_d.json</c> dans un dossier.</summary>
        public static TierDConfig LoadTierDFromDirectory(string directory)
        {
            if (directory == null)
            {
                throw new ArgumentNullException(nameof(directory));
            }

            return LoadTierD(file => File.ReadAllText(Path.Combine(directory, file)));
        }
    }
}
