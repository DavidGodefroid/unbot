using System;
using System.Linq;
using System.Xml.Linq;

namespace Game.App
{
    /// <summary>
    /// Déclaration du schéma <c>unbot://squad</c> (ADR 0011, point 1) dans le manifeste Android : un
    /// filtre d'intention <c>VIEW</c>, <c>DEFAULT</c>, <c>BROWSABLE</c> sur l'activité qui porte
    /// <c>MAIN</c>/<c>LAUNCHER</c>, quel que soit son nom (<c>UnityPlayerActivity</c> ou
    /// <c>UnityPlayerGameActivity</c>). Appliqué au projet Gradle généré par
    /// <c>Editor/DeepLinkSetup.cs</c> ; sur iOS, le même schéma passe par <c>PlayerSettings.iOS.iOSUrlSchemes</c>.
    /// </summary>
    public static class DeepLinkManifest
    {
        /// <summary>Schéma des liens d'escouade, celui de <c>QrPayload.Prefix</c>.</summary>
        public const string Scheme = "unbot";

        /// <summary>Hôte des liens d'escouade.</summary>
        public const string Host = "squad";

        public static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

        /// <summary>Ajoute le filtre à l'activité de lancement ; sans effet s'il y est déjà.</summary>
        /// <returns>Le manifeste, modifié ou non.</returns>
        /// <exception cref="InvalidOperationException">Aucune activité de lancement.</exception>
        public static string AddToLauncherActivity(string manifestXml)
        {
            XDocument document = XDocument.Parse(manifestXml ?? throw new ArgumentNullException(nameof(manifestXml)), LoadOptions.PreserveWhitespace);
            XElement activity = document.Descendants("activity").FirstOrDefault(IsLauncher)
                ?? throw new InvalidOperationException("Manifeste sans activité MAIN/LAUNCHER : lien profond non déclaré.");
            if (activity.Elements("intent-filter").Any(HandlesSquadLinks))
            {
                return manifestXml;
            }

            activity.Add(new XElement(
                "intent-filter",
                new XElement("action", new XAttribute(Android + "name", "android.intent.action.VIEW")),
                new XElement("category", new XAttribute(Android + "name", "android.intent.category.DEFAULT")),
                new XElement("category", new XAttribute(Android + "name", "android.intent.category.BROWSABLE")),
                new XElement("data", new XAttribute(Android + "scheme", Scheme), new XAttribute(Android + "host", Host))));
            return document.Declaration == null ? document.ToString(SaveOptions.DisableFormatting)
                : document.Declaration + document.ToString(SaveOptions.DisableFormatting);
        }

        /// <summary>Vrai si l'activité porte <c>MAIN</c> et <c>LAUNCHER</c> dans un même filtre.</summary>
        public static bool IsLauncher(XElement activity)
        {
            return activity.Elements("intent-filter").Any(f =>
                Has(f, "action", "android.intent.action.MAIN") && Has(f, "category", "android.intent.category.LAUNCHER"));
        }

        /// <summary>Vrai si le filtre ouvre déjà les liens <c>unbot://squad</c>.</summary>
        public static bool HandlesSquadLinks(XElement filter)
        {
            return Has(filter, "action", "android.intent.action.VIEW")
                && filter.Elements("data").Any(d => (string)d.Attribute(Android + "scheme") == Scheme && (string)d.Attribute(Android + "host") == Host);
        }

        private static bool Has(XElement filter, string element, string name)
        {
            return filter.Elements(element).Any(e => (string)e.Attribute(Android + "name") == name);
        }
    }
}
