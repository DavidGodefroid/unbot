using System;
using System.Collections.Generic;

namespace Game.Net
{
    /// <summary>
    /// File des résumés de rencontre dont l'envoi a échoué faute de réseau, dans l'ordre des
    /// combats. Bornée : au-delà de la capacité, le plus ancien est abandonné (une rencontre
    /// expire de toute façon une heure après son émission). Un résumé déjà présent pour la même
    /// rencontre est remplacé sur place. En mémoire seulement : rien n'est écrit sur disque, la
    /// file est perdue si l'appli est fermée.
    /// </summary>
    public sealed class PendingCompletions
    {
        private readonly object _gate = new object();
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly int _capacity;

        public PendingCompletions(int capacity)
        {
            _capacity = capacity >= 1 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        /// <summary>Ajoute un résumé déjà sérialisé. Rend l'identifiant de la rencontre abandonnée pour
        /// faire de la place, ou <c>null</c>.</summary>
        public string Add(string encounterId, string payload)
        {
            lock (_gate)
            {
                int existing = _entries.FindIndex(entry => entry.EncounterId == encounterId);
                if (existing >= 0)
                {
                    _entries[existing] = new Entry(encounterId, payload);
                    return null;
                }

                _entries.Add(new Entry(encounterId, payload));
                if (_entries.Count <= _capacity)
                {
                    return null;
                }

                string dropped = _entries[0].EncounterId;
                _entries.RemoveAt(0);
                return dropped;
            }
        }

        /// <summary>Le plus ancien résumé, sans le retirer.</summary>
        public bool TryPeek(out string encounterId, out string payload)
        {
            lock (_gate)
            {
                bool any = _entries.Count > 0;
                encounterId = any ? _entries[0].EncounterId : null;
                payload = any ? _entries[0].Payload : null;
                return any;
            }
        }

        /// <summary>Retire le résumé de cette rencontre, s'il est encore là.</summary>
        public void Remove(string encounterId)
        {
            lock (_gate)
            {
                _entries.RemoveAll(entry => entry.EncounterId == encounterId);
            }
        }

        private readonly struct Entry
        {
            public Entry(string encounterId, string payload)
            {
                EncounterId = encounterId;
                Payload = payload;
            }

            public string EncounterId { get; }

            public string Payload { get; }
        }
    }
}
