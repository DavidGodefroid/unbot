using System.Collections.Generic;

namespace Game.Net
{
    /// <summary>
    /// Ce qu'un build de release exige de l'adresse du serveur. Fonction pure, sur les valeurs
    /// brutes de la configuration : elle sert au script d'éditeur <c>NetBuildCheck</c>, qui fait
    /// échouer le build, et à <see cref="NakamaEndpoint.IsFitForRelease"/>.
    /// </summary>
    public static class NakamaReleaseCheck
    {
        /// <summary>
        /// Raisons de refuser cette configuration dans un build de release ; liste vide si elle convient.
        /// <list type="bullet">
        /// <item>l'hôte n'est pas vide ;</item>
        /// <item>le schéma est <c>https</c>, sauf vers <c>localhost</c> ou <c>127.0.0.1</c> ;</item>
        /// <item>la clé de serveur n'est ni vide ni la clé de développement par défaut
        /// (<see cref="NakamaEndpoint.DevelopmentServerKey"/>), quel que soit l'hôte.</item>
        /// </list>
        /// Les messages ne citent jamais la clé.
        /// </summary>
        public static IReadOnlyList<string> Problems(string scheme, string host, string serverKey)
        {
            var problems = new List<string>();
            host = host == null ? string.Empty : host.Trim();
            if (host.Length == 0)
            {
                problems.Add("l'hôte du serveur est vide");
            }
            else if (scheme != "https" && !IsLoopback(host))
            {
                problems.Add("le schéma doit être https vers " + host + " (reçu : " + (string.IsNullOrEmpty(scheme) ? "aucun" : scheme) + ")");
            }

            if (string.IsNullOrEmpty(serverKey))
            {
                problems.Add("la clé de serveur est vide");
            }
            else if (serverKey == NakamaEndpoint.DevelopmentServerKey)
            {
                problems.Add("la clé de serveur est la clé de développement par défaut");
            }

            return problems;
        }

        public static bool IsFitForRelease(string scheme, string host, string serverKey)
        {
            return Problems(scheme, host, serverKey).Count == 0;
        }

        /// <summary>Seuls hôtes joignables en clair dans un build de release.</summary>
        public static bool IsLoopback(string host)
        {
            return host == "localhost" || host == "127.0.0.1";
        }
    }
}
