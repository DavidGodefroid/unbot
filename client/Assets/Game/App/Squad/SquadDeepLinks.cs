using System;
using System.Collections.Concurrent;
using UnityEngine;

namespace Game.App
{
    /// <summary>
    /// Liens profonds du système, remis au fil du jeu (<c>SquadLinkTarget.Offer</c>) : <c>Application.absoluteURL</c> au
    /// lancement (application ouverte par le lien), <c>Application.deepLinkActivated</c> ensuite (API lues
    /// dans UnityCsReference 6000.3.29f1, <c>Runtime/Export/Application/Application.cs</c> et
    /// <c>Application.bindings.cs</c>). Le rappel est mis en file et remis par <see cref="Drain"/>,
    /// sur le fil du jeu. Aucun réseau ici : le routeur attend le consentement.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// </summary>
    public sealed class DeepLinkSource : IDisposable
    {
        private readonly Action<string> _offer;
        private readonly ConcurrentQueue<string> _received = new ConcurrentQueue<string>();

        public DeepLinkSource(Action<string> offer)
        {
            _offer = offer ?? throw new ArgumentNullException(nameof(offer));
            Application.deepLinkActivated += OnDeepLink;
            if (!string.IsNullOrEmpty(Application.absoluteURL))
            {
                _received.Enqueue(Application.absoluteURL);
            }
        }

        /// <summary>À chaque image, avant <c>SquadLinkRouter.Update</c>.</summary>
        public void Drain()
        {
            while (_received.TryDequeue(out string url))
            {
                _offer(url);
            }
        }

        public void Dispose() => Application.deepLinkActivated -= OnDeepLink;

        private void OnDeepLink(string url) => _received.Enqueue(url);
    }
}
