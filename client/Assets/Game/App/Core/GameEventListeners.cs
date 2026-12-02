using Game.Core.Simulation;

namespace Game.App
{
    /// <summary>Écouteur des événements de jeu, appelé une fois par événement, dans l'ordre du pas.
    /// Le son et l'haptique (jalon M3) s'y brancheront.</summary>
    public interface IGameEventListener
    {
        void OnGameEvent(in GameEvent gameEvent);
    }

    /// <summary>Son et haptique de M2 : rien. L'interface existe pour que M3 n'ait qu'à s'y brancher.</summary>
    public sealed class SilentFeedback : IGameEventListener
    {
        public void OnGameEvent(in GameEvent gameEvent)
        {
        }
    }
}
