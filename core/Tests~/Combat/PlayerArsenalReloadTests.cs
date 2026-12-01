using System;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Xunit;
using static Game.Core.Tests.Combat.CombatTestData;

namespace Game.Core.Tests.Combat
{
    /// <summary>Chargeur, réserve, rechargement et caisses de munitions (section 2 et annexe A).</summary>
    public class PlayerArsenalReloadTests
    {
        private static readonly WeaponsConfig Weapons = Config.Weapons;

        // Appui répété à chaque pas : le joueur martèle le bouton plus vite que la cadence.
        private static readonly WeaponInput Tapped = new WeaponInput(triggerHeld: true, triggerPressed: true);

        [Theory]
        [InlineData(WeaponId.Pistol, 12, 36)] // 1,2 s
        [InlineData(WeaponId.AssaultRifle, 30, 60)] // 2,0 s
        [InlineData(WeaponId.SniperRifle, 5, 84)] // 2,8 s
        public void Empty_magazine_reloads_automatically_and_blocks_fire(WeaponId id, int magazine, int reloadTicks)
        {
            PlayerArsenal arsenal = Equipped(Weapons, id);
            arsenal.AddAmmoCrate();
            int? reserveBefore = arsenal.Reserve(id);

            // 20 s au plus : le chargeur le plus long à vider est celui du fusil de précision (5,7 s).
            int shots = RunUntil(arsenal, Tapped, () => arsenal.IsReloading);

            // Le rechargement a commencé au pas du dernier tir : il dure reloadTicks pas de plus.
            Assert.Equal(magazine, shots);
            Assert.Equal(0, arsenal.Magazine(id));
            Assert.Equal(0, Run(arsenal, reloadTicks - 1, Tapped));
            Assert.True(arsenal.IsReloading);
            Assert.Equal(1, Run(arsenal, 1, Tapped));
            Assert.False(arsenal.IsReloading);
            Assert.Equal(magazine - 1, arsenal.Magazine(id));
            Assert.Equal(reserveBefore - magazine, arsenal.Reserve(id));
        }

        [Fact]
        public void Pistol_reserve_is_unlimited()
        {
            var arsenal = new PlayerArsenal(Weapons, 1);

            // 60 s de tir : 12 balles en 3,67 s puis 1,2 s de rechargement, soit plus de 12 chargeurs.
            int shots = Run(arsenal, 1800, Tapped);

            Assert.Null(arsenal.Reserve(WeaponId.Pistol));
            Assert.InRange(shots, 144, 156);
            Assert.False(arsenal.IsDry);
        }

        [Fact]
        public void Manual_reload_refills_from_the_reserve_then_partially_then_runs_dry()
        {
            PlayerArsenal arsenal = Equipped(Weapons, WeaponId.AssaultRifle);
            Assert.Equal(0, arsenal.Reserve(WeaponId.AssaultRifle));
            Assert.True(arsenal.AddAmmoCrate()); // +60

            // Chargeur plein : la demande est ignorée.
            arsenal.Tick(TickSeconds, new WeaponInput(reload: true));
            Assert.False(arsenal.IsReloading);

            // 10 balles tirées, rechargement manuel : 10 prises sur la réserve, les 20 restantes gardées.
            Assert.Equal(10, FireShots(arsenal, 10));
            arsenal.Tick(TickSeconds, new WeaponInput(reload: true));
            Assert.True(arsenal.IsReloading);
            Assert.Equal(0, Run(arsenal, 59, new WeaponInput(triggerHeld: true, reload: true)));
            Run(arsenal, 1, default);
            Assert.False(arsenal.IsReloading);
            Assert.Equal(30, arsenal.Magazine(WeaponId.AssaultRifle));
            Assert.Equal(50, arsenal.Reserve(WeaponId.AssaultRifle));

            // Chargeur vidé deux fois : 50 → 20 → 0, le dernier rechargement est partiel.
            Assert.Equal(30, FireShots(arsenal, 30));
            Run(arsenal, 60, default);
            Assert.Equal(20, arsenal.Reserve(WeaponId.AssaultRifle));
            Assert.Equal(30, FireShots(arsenal, 30));
            Run(arsenal, 60, default);
            Assert.Equal(20, arsenal.Magazine(WeaponId.AssaultRifle));
            Assert.Equal(0, arsenal.Reserve(WeaponId.AssaultRifle));

            // Réserve vide : plus de rechargement, l'arme est à sec.
            Assert.Equal(20, FireShots(arsenal, 20));
            Assert.True(arsenal.IsDry);
            Assert.False(arsenal.IsReloading);
            Assert.Equal(0, Run(arsenal, 90, new WeaponInput(triggerHeld: true, reload: true)));

            // Une caisse ramassée à sec relance le rechargement tout seul.
            arsenal.AddAmmoCrate();
            Run(arsenal, 1, default);
            Assert.True(arsenal.IsReloading);
        }

        [Theory]
        [InlineData(WeaponId.AssaultRifle, 60, 180)]
        [InlineData(WeaponId.SniperRifle, 10, 30)]
        public void Ammo_crate_adds_its_refill_up_to_the_reserve_maximum(WeaponId id, int refill, int reserveMax)
        {
            var arsenal = new PlayerArsenal(Weapons, 8);

            for (int crates = 1; crates <= 3; crates++)
            {
                Assert.True(arsenal.AddAmmoCrate());
                Assert.Equal(Math.Min(crates * refill, reserveMax), arsenal.Reserve(id));
            }

            Assert.False(arsenal.AddAmmoCrate());
            Assert.Equal(reserveMax, arsenal.Reserve(id));
        }

        [Fact]
        public void Ammo_crate_gives_nothing_to_the_pistol_or_to_locked_weapons()
        {
            var arsenal = new PlayerArsenal(Weapons, 1);

            Assert.False(arsenal.AddAmmoCrate());
            Assert.Null(arsenal.Reserve(WeaponId.Pistol));
            Assert.Equal(0, arsenal.Reserve(WeaponId.AssaultRifle));
        }

        /// <summary>Tient la détente (en martelant) jusqu'à <paramref name="count"/> tirs, 20 s au plus.</summary>
        private static int FireShots(PlayerArsenal arsenal, int count)
        {
            int shots = 0;
            for (int i = 0; i < 600 && shots < count; i++)
            {
                shots += Run(arsenal, 1, Tapped);
            }

            return shots;
        }
    }
}
