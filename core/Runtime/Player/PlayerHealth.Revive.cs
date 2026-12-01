using System;
using Game.Core.Contracts;

namespace Game.Core.Player
{
    /// <content>Relève d'un joueur à terre (escouade).</content>
    public sealed partial class PlayerHealth
    {
        /// <summary>
        /// Point d'entrée unique du pas en escouade : la relève d'abord, les minuteries ensuite. Si le
        /// maintien de relève aboutit au pas même où le temps à terre expire, le joueur est relevé.
        /// La progression de relève monte tant qu'un coéquipier est à une distance strictement inférieure
        /// au rayon (« à moins de 2 m » : 2 m exactement ne compte pas) et retombe à zéro dès qu'il s'éloigne.
        /// </summary>
        /// <param name="dt">Durée du pas en secondes, finie et positive ou nulle.</param>
        /// <param name="inCover">Vrai si aucun robot vivant n'a de ligne dégagée vers la caméra (section 4).</param>
        /// <param name="nearestTeammateDistanceMeters">Distance du coéquipier en jeu le plus proche ; <see cref="float.PositiveInfinity"/> s'il n'y en a pas.</param>
        /// <param name="healthOnRevive">Vie rendue si la relève aboutit pendant ce pas (non chiffrée par la spec), entre 1 et la vie maximale.</param>
        /// <returns>Vrai si le joueur vient d'être relevé.</returns>
        public bool Tick(float dt, bool inCover, float nearestTeammateDistanceMeters, int healthOnRevive)
        {
            ValidateStep(dt);
            bool revived = AdvanceRevive(dt, nearestTeammateDistanceMeters, healthOnRevive);
            Tick(dt, inCover);
            return revived;
        }

        /// <summary>Relève immédiate (décision du serveur de match, ou fin du maintien local).</summary>
        /// <param name="health">Vie rendue, entre 1 et la vie maximale.</param>
        /// <returns>Faux si le joueur n'était pas à terre.</returns>
        public bool Revive(int health)
        {
            if (health < 1 || health > _config.MaxHealth)
            {
                throw new ArgumentOutOfRangeException(nameof(health), health, "Vie de relève hors bornes.");
            }

            if (_status != PlayerStatus.Downed)
            {
                return false;
            }

            _status = PlayerStatus.Alive;
            _health = health;
            _sinceDamage = 0.0;
            _reviveProgress = 0.0;
            Changed?.Invoke(PlayerLifeEvent.Revived);
            return true;
        }

        private bool AdvanceRevive(float dt, float nearestTeammateDistanceMeters, int healthOnRevive)
        {
            if (_status != PlayerStatus.Downed)
            {
                return false;
            }

            if (!(nearestTeammateDistanceMeters < _config.ReviveRadiusMeters))
            {
                _reviveProgress = 0.0;
                return false;
            }

            _reviveProgress += dt;
            return _reviveProgress >= _config.ReviveHoldSeconds - Epsilon && Revive(healthOnRevive);
        }
    }
}
