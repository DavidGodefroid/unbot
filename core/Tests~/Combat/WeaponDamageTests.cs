using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using Xunit;

namespace Game.Core.Tests.Combat
{
    /// <summary>Annexe A : baisse linéaire jusqu'à 50 % au double de la portée utile, point faible ×2.</summary>
    public class WeaponDamageTests
    {
        private static readonly WeaponsConfig Weapons = CombatTestData.Config.Weapons;

        [Theory]
        [InlineData(WeaponId.Pistol, 1f, 20f)]
        [InlineData(WeaponId.Pistol, 15f, 20f)]
        [InlineData(WeaponId.Pistol, 22.5f, 15f)]
        [InlineData(WeaponId.Pistol, 30f, 10f)]
        [InlineData(WeaponId.Pistol, 45f, 10f)]
        [InlineData(WeaponId.AssaultRifle, 30f, 14f)]
        [InlineData(WeaponId.AssaultRifle, 45f, 10.5f)]
        [InlineData(WeaponId.AssaultRifle, 60f, 7f)]
        [InlineData(WeaponId.AssaultRifle, 90f, 7f)]
        [InlineData(WeaponId.SniperRifle, 80f, 120f)]
        [InlineData(WeaponId.SniperRifle, 120f, 90f)]
        [InlineData(WeaponId.SniperRifle, 160f, 60f)]
        [InlineData(WeaponId.SniperRifle, 240f, 60f)]
        public void Damage_falls_linearly_to_half_at_twice_the_effective_range(WeaponId id, float distance, float expected)
        {
            Assert.Equal(expected, WeaponDamage.Compute(Weapons, Weapons[id], distance, weakPoint: false), 3);
        }

        [Theory]
        [InlineData(WeaponId.Pistol, 15f, 40f)]
        [InlineData(WeaponId.Pistol, 22.5f, 30f)]
        [InlineData(WeaponId.Pistol, 45f, 20f)]
        [InlineData(WeaponId.AssaultRifle, 30f, 28f)]
        [InlineData(WeaponId.AssaultRifle, 45f, 21f)]
        [InlineData(WeaponId.SniperRifle, 80f, 240f)]
        [InlineData(WeaponId.SniperRifle, 160f, 120f)]
        public void Weak_point_doubles_damage_after_falloff(WeaponId id, float distance, float expected)
        {
            Assert.Equal(expected, WeaponDamage.Compute(Weapons, Weapons[id], distance, weakPoint: true), 3);
        }

        [Theory]
        [InlineData(15f, 1f)]
        [InlineData(18.75f, 0.875f)]
        [InlineData(22.5f, 0.75f)]
        [InlineData(30f, 0.5f)]
        [InlineData(1000f, 0.5f)]
        public void Falloff_factor_for_the_pistol(float distance, float expected)
        {
            Assert.Equal(expected, WeaponDamage.FalloffFactor(Weapons, Weapons[WeaponId.Pistol], distance), 4);
        }
    }
}
