using System.Collections.Generic;
using System.Numerics;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Spawning;

namespace Game.App
{
    /// <content>
    /// Objets à ramasser en escouade (section 5 : le serveur détient le butin ; annexe D, messages 9, 11
    /// et 12). Les objets placés du dernier <c>WaveState</c>, moins ceux déjà donnés, s'affichent dans le
    /// repère local. Un joueur qui joue, en vie, à moins de <c>pickup_radius_m</c> (au sol) d'un objet qui
    /// lui servirait le réclame (<c>PickupClaim</c>), au plus une fois par <see cref="ClaimRetrySeconds"/> :
    /// le serveur donne l'objet au premier qui le réclame à portée. Donné à ce joueur (<c>PickupGranted</c>),
    /// une caisse de munitions remplit ses réserves et une caisse d'arme lui prête l'arme, comme sur le
    /// serveur ; la vie rendue par une trousse vient du serveur (<c>ScoreUpdate</c>).
    /// Un objet que l'hôte n'a pas encore placé n'a pas de position dans <c>WaveState</c> (champ absent, lu
    /// comme l'origine exacte du repère de l'escouade) : il n'est ni affiché ni réclamé.
    /// </content>
    public sealed partial class SquadSession
    {
        /// <summary>Délai avant de réclamer de nouveau un objet sans réponse, en secondes : constante
        /// technique (latence, refus d'un objet devenu sans effet), pas une règle d'équilibrage.</summary>
        public const double ClaimRetrySeconds = 1.0;

        private readonly List<PickupEvent> _pickups = new List<PickupEvent>();
        private readonly List<PickupEvent> _collected = new List<PickupEvent>();
        private readonly Dictionary<uint, double> _claimedAt = new Dictionary<uint, double>();

        /// <summary>Objets au sol après le dernier pas, repère local.</summary>
        public IReadOnlyList<PickupEvent> Pickups => _pickups;

        /// <summary>Objets donnés à ce joueur pendant le dernier pas (son du ramassage, du soin).</summary>
        public IReadOnlyList<PickupEvent> Collected => _collected;

        /// <summary>Objets donnés pendant ce pas : effet sur l'arsenal du joueur à qui ils sont donnés,
        /// avant le pas de l'hôte, qui lit sa réserve (<see cref="ReserveFractionAsServer"/>).</summary>
        private void TakeGrants(uint seat)
        {
            IReadOnlyList<PickupData> known = State.Wave?.Pickups ?? System.Array.Empty<PickupData>();
            _collected.Clear();
            while (State.NewGrants.Count > 0)
            {
                PickupGrantedMessage granted = State.NewGrants.Dequeue();
                PickupData item = Find(known, granted.PickupId);
                if (seat != 0 && granted.Seat == seat && item != null)
                {
                    Apply(item);
                    _collected.Add(ToEvent(PickupEventKind.PickedUp, item));
                }
            }
        }

        /// <summary>Part de réserve de l'arme en main, calculée comme le serveur
        /// (<c>arsenal.reserveFraction</c> de <c>server/internal/squad/combat.go</c>) : 1 pour une arme absente,
        /// à réserve illimitée ou de réserve maximale nulle.</summary>
        public static float ReserveFractionAsServer(PlayerArsenal arsenal, WeaponId weapon)
        {
            int? max = arsenal.Weapons[weapon].ReserveMax;
            return arsenal.IsAvailable(weapon) && max > 0 ? (float)arsenal.Reserve(weapon).GetValueOrDefault() / max.Value : 1f;
        }

        private void TrackPickups(double now, Vector3 eye, bool playing)
        {
            IReadOnlyList<PickupData> known = State.Wave?.Pickups ?? System.Array.Empty<PickupData>();
            _pickups.Clear();
            bool canClaim = playing && OwnStatus == PlayerStatus.Alive;
            float radius = _config.Pickups.PickupRadiusMeters;
            for (int i = 0; i < known.Count; i++)
            {
                PickupData item = known[i];
                if (item.Position == Vector3.Zero || State.GrantedPickups.Contains(item.PickupId))
                {
                    continue; // pas encore placé, ou déjà donné
                }

                PickupEvent shown = ToEvent(PickupEventKind.Spawned, item);
                _pickups.Add(shown);
                Vector3 at = shown.Position;
                bool near = Vector2.Distance(new Vector2(eye.X, eye.Z), new Vector2(at.X, at.Z)) <= radius;
                bool due = !_claimedAt.TryGetValue(item.PickupId, out double last) || now - last >= ClaimRetrySeconds;
                if (canClaim && near && due && Useful(item))
                {
                    _claimedAt[item.PickupId] = now;
                    _match.Send(new PickupClaimMessage { PickupId = item.PickupId });
                }
            }
        }

        private static PickupData Find(IReadOnlyList<PickupData> pickups, uint id)
        {
            for (int i = 0; i < pickups.Count; i++)
            {
                if (pickups[i].PickupId == id)
                {
                    return pickups[i];
                }
            }

            return null;
        }

        private PickupEvent ToEvent(PickupEventKind kind, PickupData item)
        {
            bool crate = item.Type == PickupType.WeaponCrate;
            int ammo = crate && _config.Pickups.WeaponCrateLoanAmmo.TryGetValue(item.Weapon, out int loan) ? loan : 0;
            return new PickupEvent(kind, item.PickupId, item.Type, _frame.SquadToLocal(item.Position), 0, crate ? item.Weapon : (WeaponId?)null, ammo, item.PickupId);
        }

        /// <summary>L'objet aurait un effet (sinon le serveur le refuse et le laisse au sol).</summary>
        private bool Useful(PickupData item)
        {
            switch (item.Type)
            {
                case PickupType.Medkit:
                    return Health < _config.Player.MaxHealth;
                case PickupType.AmmoCrate:
                    for (int i = 0; i < _config.Weapons.All.Count; i++)
                    {
                        WeaponId weapon = _config.Weapons.All[i].Id;
                        if (Arsenal.IsAvailable(weapon) && Arsenal.ReserveFraction(weapon) < 1f)
                        {
                            return true;
                        }
                    }

                    return false;
                default:
                    return !Arsenal.IsAvailable(item.Weapon) || Arsenal.IsLoaned(item.Weapon);
            }
        }

        private void Apply(PickupData item)
        {
            if (item.Type == PickupType.AmmoCrate)
            {
                Arsenal.AddAmmoCrate();
            }
            else if (item.Type == PickupType.WeaponCrate && _config.Pickups.WeaponCrateLoanAmmo.TryGetValue(item.Weapon, out int ammo) && ammo > 0)
            {
                Arsenal.LoanWeapon(item.Weapon, ammo);
            }
        }
    }
}
