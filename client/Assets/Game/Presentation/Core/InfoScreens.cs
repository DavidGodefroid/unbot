using System;
using Game.Core.Simulation;

namespace Game.Presentation
{
    /// <summary>
    /// Écran Zone : niveau de menace de la cellule (section 2 : de 1 à 5, change toutes les
    /// 30 minutes). Sans localisation, la menace est fixe et la cellule n'a pas d'effet (annexe C,
    /// Permissions). Pas de carte : la carte du monde est hors v1 (section 1).
    /// </summary>
    public readonly struct ZoneInfo
    {
        public ZoneInfo(int threatLevel, bool fixedThreat, bool known)
        {
            (ThreatLevel, FixedThreat, Known) = (threatLevel, fixedThreat, known);
        }

        public int ThreatLevel { get; }

        /// <summary>Localisation refusée : menace fixe, sans effet de cellule.</summary>
        public bool FixedThreat { get; }

        /// <summary>Faux tant que la menace n'est pas connue (serveur pas encore joint, hors connexion).</summary>
        public bool Known { get; }

        /// <summary>Clé du texte principal ; argument : <see cref="ThreatLevel"/>.</summary>
        public string MessageKey => FixedThreat ? TextKey.ZoneFixedThreat : Known ? TextKey.ZoneThreat : TextKey.ZoneUnknown;

        /// <param name="simulation">Simulation en cours.</param>
        /// <param name="locationGranted">Localisation accordée et cellule connue.</param>
        /// <param name="threatWithoutLocation">Menace fixe sans localisation (<c>balance/spawn.json</c>).</param>
        public static ZoneInfo From(GameSimulation simulation, bool locationGranted, int threatWithoutLocation)
        {
            _ = simulation ?? throw new ArgumentNullException(nameof(simulation));
            if (!locationGranted)
            {
                return new ZoneInfo(threatWithoutLocation, true, true);
            }

            int threat = simulation.CellThreatLevel;
            return new ZoneInfo(threat, false, threat > 0);
        }
    }
}
