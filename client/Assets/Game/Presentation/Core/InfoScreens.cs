using System;
using System.Collections.Generic;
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

    /// <summary>Une ligne de l'écran des licences : un composant tiers embarqué et sa licence.</summary>
    public readonly struct CreditLine
    {
        public CreditLine(string component, string license)
        {
            (Component, License) = (component, license);
        }

        /// <summary>Nom propre : non traduit.</summary>
        public string Component { get; }

        /// <summary>Identifiant SPDX ou nom de la licence : non traduit.</summary>
        public string License { get; }
    }

    /// <summary>
    /// Contenu de l'écran Licences : le jeu, puis les paquets de <c>client/Packages/manifest.json</c>.
    /// Licences lues à la source le 2026-12-02 (fichier LICENSE au tag), sauf mention : AR Foundation
    /// 6.3.5 (Unity Companion License, LICENSE.md du paquet) ; Nakama .NET 3.23.0 (Apache-2.0,
    /// embarqué par le SDK Unity, dont le dépôt n'a pas de fichier LICENSE lisible au tag : non
    /// confirmée pour le paquet Unity) ; UniTask 2.5.11 et VContainer 1.19.0 (MIT). ARKit, ARCore,
    /// URP et Input System : Unity Companion License supposée comme AR Foundation, NON CONFIRMÉE.
    /// À compléter à chaque dépendance ou asset ajouté (<c>docs/assets-licenses.md</c> : une mention
    /// imposée par la licence d'un asset doit apparaître ici).
    /// </summary>
    public static class Credits
    {
        public static readonly IReadOnlyList<CreditLine> Lines = new[]
        {
            new CreditLine("Unbot", "Apache-2.0"),
            new CreditLine("AR Foundation, ARKit XR Plug-in, ARCore XR Plug-in", "Unity Companion License"),
            new CreditLine("Universal Render Pipeline, Input System", "Unity Companion License"),
            new CreditLine("Nakama Unity SDK, Nakama .NET", "Apache-2.0"),
            new CreditLine("UniTask", "MIT"),
            new CreditLine("VContainer", "MIT"),
        };
    }
}
