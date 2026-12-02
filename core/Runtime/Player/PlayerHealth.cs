using System;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Core.Player
{
    /// <summary>Changements d'état signalés par <see cref="PlayerHealth"/>.</summary>
    public enum PlayerLifeEvent
    {
        /// <summary>Escouade : vie à zéro, le joueur attend une relève. La série n'est pas encore perdue.</summary>
        Downed = 0,

        /// <summary>Escouade : relevé par un coéquipier. La série continue.</summary>
        Revived = 1,

        /// <summary>
        /// Mort : en solo dès que la vie tombe à zéro, en escouade à la fin du temps à terre sans relève.
        /// La série retombe à zéro et les armes prêtées sont perdues ; la récupération commence.
        /// </summary>
        Died = 2,

        /// <summary>Fin de la récupération : vie pleine, retour au scan.</summary>
        Recovered = 3,
    }

    /// <summary>
    /// Vie d'un joueur : dégâts, régénération, trousse, mort, à terre et relève
    /// (docs/spec.md, section 2, « Vie, soin, mort »). Toutes les valeurs viennent de <see cref="PlayerConfig"/>.
    /// </summary>
    /// <remarks>
    /// <para>Régénération : le délai compte le temps depuis le dernier dégât, à couvert ou non ; passé ce
    /// délai, la vie remonte pendant les pas où le joueur est à couvert. Elle ne dépasse jamais le plafond
    /// et ne touche pas une vie déjà au-dessus. Le pas qui franchit le délai ne régénère que pour la part
    /// de temps au-delà du délai : le résultat ne dépend pas du découpage en pas.</para>
    /// <para>Pause : elle ne gèle que l'état <see cref="PlayerStatus.Alive"/> (ni dégâts, ni soin, ni
    /// régénération, délai figé). Les minuteries « à terre » et « récupération » continuent de courir.</para>
    /// </remarks>
    public sealed partial class PlayerHealth
    {
        // Tolérance numérique sur les sommes de pas en virgule flottante, pas un réglage.
        private const double Epsilon = 1e-4;

        private readonly PlayerConfig _config;
        private double _health;
        private double _sinceDamage;
        private double _timer;
        private double _reviveProgress;
        private PlayerStatus _status = PlayerStatus.Alive;
        private bool _paused;

        /// <param name="config">Réglages de <c>balance/player.json</c>.</param>
        /// <param name="inSquad">Vrai en escouade : la vie à zéro met « à terre » au lieu de tuer.</param>
        public PlayerHealth(PlayerConfig config, bool inSquad)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            InSquad = inSquad;
            _health = config.MaxHealth;
        }

        /// <summary>Signale chaque changement d'état, pendant l'appel qui le provoque.</summary>
        public event Action<PlayerLifeEvent>? Changed;

        public bool InSquad { get; }

        /// <summary>Vie exacte, fraction de régénération comprise. Zéro à terre et en récupération.</summary>
        public float Health => (float)_health;

        /// <summary>Vie entière pour l'affichage et le réseau : entier inférieur, au moins 1 tant que la vie n'est pas nulle.</summary>
        public int HealthPoints => _health <= 0.0 ? 0 : Math.Max(1, (int)Math.Floor(_health + Epsilon));

        public int MaxHealth => _config.MaxHealth;

        public PlayerStatus Status =>
            _paused && _status == PlayerStatus.Alive ? PlayerStatus.Paused : _status;

        /// <summary>Vrai seulement dans l'état <see cref="PlayerStatus.Alive"/> (ni pause, ni à terre, ni récupération).</summary>
        public bool CanPlay => Status == PlayerStatus.Alive;

        /// <summary>Secondes restantes à terre ou en récupération, zéro sinon.</summary>
        public float StatusSecondsRemaining => _status == PlayerStatus.Alive ? 0f : (float)Math.Max(0.0, _timer);

        /// <summary>Secondes de présence continue d'un coéquipier à portée de relève (escouade, à terre).</summary>
        public float ReviveProgressSeconds => (float)_reviveProgress;

        /// <summary>Met en pause ou reprend (vitesse, suivi AR perdu, bouton).</summary>
        public void SetPaused(bool paused) => _paused = paused;

        /// <summary>
        /// Applique des dégâts. Ignorés hors de l'état <see cref="PlayerStatus.Alive"/>.
        /// Tout dégât strictement positif relance le délai de régénération.
        /// </summary>
        public void ApplyDamage(int amount)
        {
            if (amount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(amount), amount, "Dégâts négatifs.");
            }

            if (amount == 0 || !CanPlay)
            {
                return;
            }

            _sinceDamage = 0.0;
            _health -= amount;
            if (_health > 0.0)
            {
                return;
            }

            _health = 0.0;
            if (InSquad)
            {
                _status = PlayerStatus.Downed;
                _timer = _config.DownedDurationSeconds;
                _reviveProgress = 0.0;
                Changed?.Invoke(PlayerLifeEvent.Downed);
            }
            else
            {
                Die();
            }
        }

        /// <summary>
        /// Trousse de soin qui rend toute la vie (section 2). Voir <see cref="Heal"/>.
        /// </summary>
        /// <returns>Vrai si la trousse a été consommée.</returns>
        public bool HealFull() => Heal(1f);

        /// <summary>
        /// Trousse de soin : rend <paramref name="healFraction"/> de la vie maximale, sans dépasser
        /// celle-ci. Sans effet hors de l'état <see cref="PlayerStatus.Alive"/> et à vie pleine : la
        /// trousse n'est alors pas consommée.
        /// </summary>
        /// <param name="healFraction">Part de la vie maximale rendue, de <c>medkit.heal_fraction</c>
        /// dans <c>balance/pickups.json</c> : 1 rend toute la vie.</param>
        /// <returns>Vrai si la trousse a été consommée.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Part nulle, négative ou non finie.</exception>
        public bool Heal(float healFraction)
        {
            if (!(healFraction > 0f) || float.IsPositiveInfinity(healFraction))
            {
                throw new ArgumentOutOfRangeException(nameof(healFraction), healFraction, "La part de vie rendue doit être positive et finie.");
            }

            if (!CanPlay || _health >= _config.MaxHealth)
            {
                return false;
            }

            _health = Math.Min(_config.MaxHealth, _health + ((double)healFraction * _config.MaxHealth));
            return true;
        }

        /// <summary>
        /// Avance d'un pas sans coéquipier à portée (solo) : régénération, temps à terre, récupération.
        /// En escouade, appeler la surcharge qui prend la distance du coéquipier le plus proche.
        /// </summary>
        /// <param name="dt">Durée du pas en secondes, finie et positive ou nulle.</param>
        /// <param name="inCover">Vrai si aucun robot vivant n'a de ligne dégagée vers la caméra (section 4).</param>
        public void Tick(float dt, bool inCover)
        {
            ValidateStep(dt);

            // Un pas plus long que le temps restant reporte le reliquat sur l'état suivant.
            double remaining = dt;
            while (_status != PlayerStatus.Alive)
            {
                if (_timer - remaining > Epsilon)
                {
                    _timer -= remaining;
                    return;
                }

                remaining = Math.Max(0.0, remaining - _timer);
                if (_status == PlayerStatus.Downed)
                {
                    Die();
                }
                else
                {
                    _status = PlayerStatus.Alive;
                    _health = _config.MaxHealth;
                    _sinceDamage = 0.0;
                    Changed?.Invoke(PlayerLifeEvent.Recovered);
                }
            }

            if (!_paused)
            {
                Regenerate(remaining, inCover);
            }
        }

        private static void ValidateStep(float dt)
        {
            if (!(dt >= 0f) || float.IsPositiveInfinity(dt))
            {
                throw new ArgumentOutOfRangeException(nameof(dt), dt, "Pas de temps invalide.");
            }
        }

        private void Die()
        {
            _status = PlayerStatus.Recovering;
            _timer = _config.SoloRecoverySeconds;
            _reviveProgress = 0.0;
            Changed?.Invoke(PlayerLifeEvent.Died);
        }

        private void Regenerate(double dt, bool inCover)
        {
            double before = _sinceDamage;
            _sinceDamage += dt;
            if (!inCover || _health >= _config.RegenCap)
            {
                return;
            }

            double active = _sinceDamage - Math.Max(before, _config.RegenDelaySeconds);
            if (active > 0.0)
            {
                _health = Math.Min(_config.RegenCap, _health + (_config.RegenRatePerSecond * active));
            }
        }
    }
}
