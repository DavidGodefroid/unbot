using System;
using System.Collections.Generic;
using Game.Core.Contracts;

namespace Game.App
{
    /// <content>
    /// Ce que le HUD de combat lit en escouade (annexe C) : groupe, entracte et robots restants d'après
    /// le serveur (<c>WaveState</c>, kills) ; armes d'après <see cref="Arsenal"/>, tenu cohérent avec celui
    /// du serveur. L'arsenal local est plus strict que celui du serveur (<c>arsenal</c> du module Go) : il
    /// compte chaque balle partie, touche ou non, quand le serveur ne compte que les <c>ShotClaim</c> ; sa
    /// cadence et son changement d'arme sont ceux de <c>Game.Core</c>, que le serveur juge avec une
    /// tolérance de 0,3 s ; un rechargement local dure le temps de rechargement de l'arme, après lequel le
    /// serveur tient le chargeur pour rechargé. Une déclaration admise par l'arsenal local l'est donc par
    /// celui du serveur. À la mort (fin du temps à terre sans relève), les armes prêtées sont retirées,
    /// comme sur le serveur.
    /// </content>
    public sealed partial class SquadSession
    {
        private WaveStateMessage _wave;
        private double _waveAt;
        private PlayerStatus _lastStatus = PlayerStatus.Alive;

        /// <summary>Rang du groupe d'après le serveur, 0 avant le premier.</summary>
        public int Wave => (int)(State.Wave?.Wave ?? 0);

        /// <summary>Secondes avant le groupe suivant, décomptées localement depuis le dernier <c>WaveState</c> ;
        /// 0 hors entracte.</summary>
        public float NextWaveSeconds { get; private set; }

        /// <summary>Robots du groupe en cours que le serveur n'a pas vus détruits ; 0 hors combat.</summary>
        public int RobotsLeft { get; private set; }

        private void TrackCombat(double now, uint seat)
        {
            WaveStateMessage wave = State.Wave;
            if (!ReferenceEquals(wave, _wave))
            {
                (_wave, _waveAt) = (wave, now);
            }

            NextWaveSeconds = wave == null || wave.Phase != MatchPhase.Intermission ? 0f
                : (float)Math.Max(0.0, (wave.NextWaveInMs / 1000.0) - (now - _waveAt));
            int left = 0;
            IReadOnlyList<RobotSpawnData> spawns = wave != null && wave.Phase == MatchPhase.Encounter ? wave.Spawns : Array.Empty<RobotSpawnData>();
            for (int i = 0; i < spawns.Count; i++)
            {
                left += State.RobotHealth.TryGetValue(spawns[i].RobotId, out int health) && health == 0 ? 0 : 1;
            }

            RobotsLeft = left;
            PlayerStatus status = State.StatusOf(seat);
            if (seat != 0 && status == PlayerStatus.Recovering && _lastStatus != PlayerStatus.Recovering)
            {
                Arsenal.OnPlayerDeath(); // le serveur retire alors les armes prêtées (onDeath)
            }

            _lastStatus = seat != 0 ? status : _lastStatus;
        }
    }
}
