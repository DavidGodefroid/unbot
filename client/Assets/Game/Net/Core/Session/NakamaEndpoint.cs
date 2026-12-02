using System;
using System.Globalization;

namespace Game.Net
{
    /// <summary>
    /// Adresse du serveur Nakama (annexe F) : <c>localhost</c> en développement, la variable
    /// <c>NAKAMA_HOST</c> ailleurs. Variables lues : <c>NAKAMA_HOST</c> (« hôte » ou « hôte:port »),
    /// <c>NAKAMA_PORT</c>, <c>NAKAMA_SCHEME</c>, <c>NAKAMA_SERVER_KEY</c>. Un téléphone n'a pas ces
    /// variables : elles sont lues AU BUILD et recopiées dans l'asset <c>NakamaConfig</c>.
    /// </summary>
    public sealed class NakamaEndpoint
    {
        /// <summary>
        /// Clé de serveur par défaut de <c>server/docker-compose.yml</c>. Elle est publique par nature
        /// (un client la contient toujours) et ne vaut que pour le serveur local de développement.
        /// </summary>
        public const string DevelopmentServerKey = "dev-only-server-key";

        public const int DefaultPort = 7350;

        public NakamaEndpoint(string scheme, string host, int port, string serverKey)
        {
            if (scheme != "http" && scheme != "https")
            {
                throw new ArgumentException("Le schéma doit être http ou https.", nameof(scheme));
            }

            if (string.IsNullOrWhiteSpace(host) || port < 1 || port > 65535 || string.IsNullOrEmpty(serverKey))
            {
                throw new ArgumentException("Hôte, port ou clé de serveur invalide.");
            }

            Scheme = scheme;
            Host = host;
            Port = port;
            ServerKey = serverKey;
        }

        public static NakamaEndpoint Development => new NakamaEndpoint("http", "localhost", DefaultPort, DevelopmentServerKey);

        public string Scheme { get; }

        public string Host { get; }

        public int Port { get; }

        public string ServerKey { get; }

        public bool IsLocal => Host == "localhost" || Host == "127.0.0.1" || Host == "::1";

        /// <summary>Faux si un serveur distant est joint en clair, ou si la clé est celle de
        /// développement : à refuser dans un build de release (<see cref="NakamaReleaseCheck"/>).</summary>
        public bool IsFitForRelease => NakamaReleaseCheck.IsFitForRelease(Scheme, Host, ServerKey);

        /// <summary>
        /// Sans <c>NAKAMA_HOST</c> : <see cref="Development"/>. Avec : cet hôte, en <c>https</c> s'il
        /// n'est pas local, sur le port donné ou 7350 par défaut (443 en https).
        /// </summary>
        public static NakamaEndpoint FromEnvironment(Func<string, string> getenv)
        {
            if (getenv == null)
            {
                throw new ArgumentNullException(nameof(getenv));
            }

            NakamaEndpoint dev = Development;
            string host = Clean(getenv("NAKAMA_HOST"));
            string port = Clean(getenv("NAKAMA_PORT"));
            if (host == null)
            {
                host = dev.Host;
            }
            else if (host.IndexOf(':') > 0 && host.IndexOf(':') == host.LastIndexOf(':'))
            {
                port = port ?? host.Substring(host.IndexOf(':') + 1);
                host = host.Substring(0, host.IndexOf(':'));
            }

            bool local = host == "localhost" || host == "127.0.0.1";
            string scheme = Clean(getenv("NAKAMA_SCHEME")) ?? (local ? "http" : "https");
            int number = scheme == "https" && !local ? 443 : DefaultPort;
            if (port != null && !int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out number))
            {
                throw new ArgumentException("NAKAMA_PORT n'est pas un entier : " + port);
            }

            return new NakamaEndpoint(scheme, host, number, Clean(getenv("NAKAMA_SERVER_KEY")) ?? dev.ServerKey);
        }

        private static string Clean(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}
