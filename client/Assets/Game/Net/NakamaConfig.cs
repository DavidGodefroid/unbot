using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// Adresse du serveur, dans un asset. ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Les valeurs par défaut
    /// sont celles du serveur local de <c>server/docker-compose.yml</c>, dont la clé est publique.
    /// Aucune clé de staging ou de production n'entre dans le dépôt : un build hors développement
    /// remplit l'asset à partir des variables <c>NAKAMA_HOST</c>, <c>NAKAMA_PORT</c>,
    /// <c>NAKAMA_SCHEME</c> et <c>NAKAMA_SERVER_KEY</c> (<see cref="NakamaEndpoint.FromEnvironment"/>,
    /// puis <see cref="Apply"/>) sans le commiter.
    /// </summary>
    [CreateAssetMenu(menuName = "Unbot/Nakama Config", fileName = "NakamaConfig")]
    public sealed class NakamaConfig : ScriptableObject
    {
        [SerializeField] private string scheme = "http";
        [SerializeField] private string host = "localhost";
        [SerializeField] private int port = NakamaEndpoint.DefaultPort;
        [SerializeField] private string serverKey = NakamaEndpoint.DevelopmentServerKey;

        public NakamaEndpoint ToEndpoint()
        {
            return new NakamaEndpoint(scheme, host, port, serverKey);
        }

        /// <summary>Raisons de refuser cet asset dans un build de release (<see cref="NakamaReleaseCheck"/>) ;
        /// vide s'il convient. Lu par le script d'éditeur <c>NetBuildCheck</c>.</summary>
        public IReadOnlyList<string> ReleaseProblems()
        {
            return NakamaReleaseCheck.Problems(scheme, host, serverKey);
        }

        public void Apply(NakamaEndpoint endpoint)
        {
            scheme = endpoint.Scheme;
            host = endpoint.Host;
            port = endpoint.Port;
            serverKey = endpoint.ServerKey;
        }
    }

    /// <summary><see cref="IKeyValueStore"/> sur <c>PlayerPrefs</c> : identifiant d'appareil et jetons de
    /// session, EN CLAIR (Keychain et Keystore : décision ultérieure). Chaque écriture appelle
    /// <c>PlayerPrefs.Save()</c> : les appelants écrivent donc le moins possible
    /// (<see cref="SessionVault"/>). À n'utiliser que depuis le thread principal.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ.</summary>
    public sealed class PlayerPrefsStore : IKeyValueStore
    {
        public string Read(string key)
        {
            return PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null;
        }

        public void Write(string key, string value)
        {
            PlayerPrefs.SetString(key, value);
            PlayerPrefs.Save();
        }

        public void Remove(string key)
        {
            PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }
    }
}
