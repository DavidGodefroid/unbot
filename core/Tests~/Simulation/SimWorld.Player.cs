using System;
using Game.Core.Testing;

namespace Game.Core.Tests.GameLoop
{
    /// <content>Le joueur simulé du banc d'essai, créé à la première utilisation.</content>
    internal sealed partial class SimWorld
    {
        private SimulatedPlayer? _player;

        /// <summary>Réglages du joueur simulé, à fixer avant le premier <see cref="Play"/>.</summary>
        public SimulatedPlayerOptions PlayerOptions { get; set; } = new SimulatedPlayerOptions();

        public SimulatedPlayer Player => _player ??= new SimulatedPlayer(Sim, Pose, Geometry, Balance, _seed + 2000, PlayerOptions);

        /// <summary>Un pas piloté par le joueur simulé.</summary>
        public void Play()
        {
            Backend.AdvanceStep();
            Sim.Step(Player.Next());
            Collect();
        }

        public void Play(int count)
        {
            for (int i = 0; i < count; i++)
            {
                Play();
            }
        }

        /// <summary>Joue jusqu'à ce que la condition soit vraie ; rend faux si le temps imparti est écoulé.</summary>
        public bool PlayUntil(Func<bool> condition, double maxSeconds)
        {
            for (int i = Steps(maxSeconds); i > 0 && !condition(); i--)
            {
                Play();
            }

            return condition();
        }
    }
}
