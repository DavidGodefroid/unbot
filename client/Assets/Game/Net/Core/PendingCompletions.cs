using System;
using System.Collections.Generic;

namespace Game.Net
{
    /// <summary>
    /// File des résumés de rencontre que le serveur n'a pas encore réglés, dans l'ordre des
    /// combats. Bornée : au-delà de la capacité, le plus ancien est abandonné (une rencontre
    /// expire de toute façon une heure après son émission). Un résumé déjà présent pour la même
    /// rencontre est remplacé sur place. Chaque résumé porte le nombre d'essais qui ont reçu une
    /// réponse hors contrat et l'instant avant lequel il n'est pas rejoué. En mémoire seulement :
    /// rien n'est écrit sur disque, la file est perdue si l'appli est fermée.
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

        /// <summary>Délai avant l'essai suivant : <paramref name="baseDelay"/> doublé à chaque essai, borné
        /// par <paramref name="maxDelay"/>.</summary>
        public static TimeSpan DelayAfter(int attempts, TimeSpan baseDelay, TimeSpan maxDelay)
        {
            TimeSpan delay = baseDelay;
            for (int i = 1; i < attempts && delay < maxDelay; i++)
            {
                delay += delay;
            }

            return delay < maxDelay ? delay : maxDelay;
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
                    _entries[existing] = new Entry(encounterId, payload, 0, TimeSpan.Zero);
                    return null;
                }

                _entries.Add(new Entry(encounterId, payload, 0, TimeSpan.Zero));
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
            return TryPeekDue(TimeSpan.MaxValue, out encounterId, out payload);
        }

        /// <summary>Le plus ancien résumé s'il peut être rejoué à l'instant <paramref name="now"/>. Un
        /// résumé reporté retient ceux qui le suivent : l'ordre des combats est gardé.</summary>
        public bool TryPeekDue(TimeSpan now, out string encounterId, out string payload)
        {
            lock (_gate)
            {
                bool due = _entries.Count > 0 && _entries[0].NotBefore <= now;
                encounterId = due ? _entries[0].EncounterId : null;
                payload = due ? _entries[0].Payload : null;
                return due;
            }
        }

        /// <summary>Le résumé de cette rencontre, où qu'il soit dans la file.</summary>
        public bool TryGet(string encounterId, out string payload)
        {
            lock (_gate)
            {
                int index = _entries.FindIndex(entry => entry.EncounterId == encounterId);
                payload = index >= 0 ? _entries[index].Payload : null;
                return index >= 0;
            }
        }

        /// <summary>Essais de ce résumé qui ont reçu une réponse hors contrat ; 0 s'il n'est pas en file.</summary>
        public int AttemptsOf(string encounterId)
        {
            lock (_gate)
            {
                int index = _entries.FindIndex(entry => entry.EncounterId == encounterId);
                return index >= 0 ? _entries[index].Attempts : 0;
            }
        }

        /// <summary>Compte un essai sans réponse du contrat et reporte le suivant de
        /// <see cref="DelayAfter"/>. Rend le nombre d'essais, 0 si le résumé n'est plus en file.</summary>
        public int Postpone(string encounterId, TimeSpan now, TimeSpan baseDelay, TimeSpan maxDelay)
        {
            lock (_gate)
            {
                int index = _entries.FindIndex(entry => entry.EncounterId == encounterId);
                if (index < 0)
                {
                    return 0;
                }

                int attempts = _entries[index].Attempts + 1;
                _entries[index] = new Entry(encounterId, _entries[index].Payload, attempts, now + DelayAfter(attempts, baseDelay, maxDelay));
                return attempts;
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
            public Entry(string encounterId, string payload, int attempts, TimeSpan notBefore)
            {
                EncounterId = encounterId;
                Payload = payload;
                Attempts = attempts;
                NotBefore = notBefore;
            }

            public string EncounterId { get; }

            public string Payload { get; }

            public int Attempts { get; }

            public TimeSpan NotBefore { get; }
        }
    }
}
