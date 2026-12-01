using System.Numerics;
using Game.Core.Contracts;

namespace Game.Core.Spawning
{
    public enum PickupEventKind
    {
        Spawned = 0,
        PickedUp = 1,
        Despawned = 2,
    }

    /// <summary>Ce qui arrive à un objet. Les effets (soin, munitions, prêt d'arme) sont appliqués par l'appelant.</summary>
    public readonly struct PickupEvent
    {
        public PickupEvent(PickupEventKind kind, uint pickupId, PickupType type, Vector3 position, int playerIndex, WeaponId? weapon, int loanAmmo, uint encounterPickupId = 0)
        {
            Kind = kind;
            PickupId = pickupId;
            Type = type;
            Position = position;
            PlayerIndex = playerIndex;
            Weapon = weapon;
            LoanAmmo = loanAmmo;
            EncounterPickupId = encounterPickupId;
        }

        public PickupEventKind Kind { get; }

        /// <summary>Identifiant attribué par <see cref="PickupDirector"/> : unique et croissant sur toute la partie.</summary>
        public uint PickupId { get; }

        /// <summary>Identifiant d'origine dans la rencontre (<c>EncounterPickup.PickupId</c>), 0 pour un objet
        /// créé par le directeur. Il n'est unique qu'au sein d'une rencontre.</summary>
        public uint EncounterPickupId { get; }

        /// <summary>Trousse : rend la part de vie <c>MedkitHealFraction</c>. Caisse de munitions :
        /// <c>AmmoCrateRefill</c> par arme équipée. Caisse d'arme : prête <see cref="Weapon"/>.</summary>
        public PickupType Type { get; }

        public Vector3 Position { get; }

        /// <summary>Indice du joueur qui ramasse, −1 pour une apparition ou une disparition.</summary>
        public int PlayerIndex { get; }

        /// <summary>Arme prêtée, pour une caisse d'arme.</summary>
        public WeaponId? Weapon { get; }

        /// <summary>Munitions prêtées avec l'arme (60 ou 10), 0 pour les autres objets.</summary>
        public int LoanAmmo { get; }
    }
}
