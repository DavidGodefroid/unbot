using System.Collections.Generic;

namespace Game.Core.Simulation
{
    /// <summary>
    /// File des événements de jeu en attente de lecture. L'appelant la lit puis la vide ; s'il ne
    /// le fait pas, elle cesse de grandir à <see cref="Capacity"/> et compte les événements perdus.
    /// Une empreinte cumulée de tous les événements émis, perdus compris, sert au test de
    /// reproductibilité.
    /// </summary>
    internal sealed class GameEventLog
    {
        /// <summary>Borne technique de mémoire, pas un réglage de jeu.</summary>
        public const int Capacity = 4096;

        private readonly List<GameEvent> _pending = new List<GameEvent>(Capacity);
        private StateHash _hash;

        public IReadOnlyList<GameEvent> Pending => _pending;

        public int Dropped { get; private set; }

        public long Emitted { get; private set; }

        public ulong Hash => _hash.Value;

        public void Add(in GameEvent gameEvent)
        {
            Emitted++;
            gameEvent.AddTo(ref _hash);
            if (_pending.Count >= Capacity)
            {
                Dropped++;
                return;
            }

            _pending.Add(gameEvent);
        }

        public void Clear() => _pending.Clear();
    }
}
