using System.Collections.Generic;

namespace Game.Presentation
{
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
    /// Seul fichier de la présentation, avec les tables de traduction, où un texte affiché est écrit
    /// en dur : des noms propres et des licences, qui ne se traduisent pas (test
    /// <c>No_view_writes_a_text_of_its_own</c>).
    /// Licences lues à la source le 2026-12-02 (fichier LICENSE au tag), sauf mention : AR Foundation
    /// 6.3.5 (Unity Companion License, LICENSE.md du paquet) ; Unity Mathematics 1.3.3 (Unity
    /// Companion License, LICENSE.md du paquet sur le miroir needle-mirror, lu le 2026-12-02) ;
    /// Nakama .NET 3.23.0 (Apache-2.0, embarqué par le SDK Unity, dont le dépôt n'a pas de fichier
    /// LICENSE lisible au tag : non confirmée pour le paquet Unity) ; UniTask 2.5.11 et VContainer
    /// 1.19.0 (MIT). ARKit, ARCore, URP et Input System : Unity Companion License supposée comme AR
    /// Foundation, NON CONFIRMÉE. À compléter à chaque dépendance ou asset ajouté
    /// (<c>docs/assets-licenses.md</c> : une mention imposée par la licence d'un asset doit apparaître ici).
    /// </summary>
    public static class Credits
    {
        public static readonly IReadOnlyList<CreditLine> Lines = new[]
        {
            new CreditLine("Unbot", "Apache-2.0"),
            new CreditLine("AR Foundation, ARKit XR Plug-in, ARCore XR Plug-in", "Unity Companion License"),
            new CreditLine("Universal Render Pipeline, Input System", "Unity Companion License"),
            new CreditLine("Unity Mathematics", "Unity Companion License"),
            new CreditLine("Nakama Unity SDK, Nakama .NET", "Apache-2.0"),
            new CreditLine("UniTask", "MIT"),
            new CreditLine("VContainer", "MIT"),
        };
    }
}
