using System.Numerics;
using Game.Core.Combat;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Entrées du joueur (états tenus et fronts) et empreinte d'état.</summary>
    public class PlayerInputTests
    {
        [Fact]
        public void Default_input_presses_nothing()
        {
            PlayerInput input = default;

            Assert.False(input.TriggerHeld || input.TriggerPressed || input.Reload || input.Zoom || input.Resume);
            Assert.Null(input.SwitchTo);
            Assert.False(input.HasEdges);
        }

        [Fact]
        public void Weapon_input_carries_every_weapon_field()
        {
            WeaponInput weapon = new PlayerInput(true, true, true, WeaponId.SniperRifle, true, true).ToWeaponInput();

            Assert.True(weapon.TriggerHeld && weapon.TriggerPressed && weapon.Reload && weapon.Zoom);
            Assert.Equal(WeaponId.SniperRifle, weapon.SwitchTo);
        }

        [Fact]
        public void Without_edges_keeps_only_the_held_states()
        {
            PlayerInput held = new PlayerInput(true, true, true, WeaponId.AssaultRifle, true, true).WithoutEdges();

            Assert.True(held.TriggerHeld && held.Zoom);
            Assert.False(held.HasEdges);
        }

        [Fact]
        public void Edges_of_an_earlier_input_are_kept_and_the_latest_weapon_switch_wins()
        {
            var earlier = new PlayerInput(triggerHeld: true, triggerPressed: true, reload: true, switchTo: WeaponId.AssaultRifle, zoom: true, resume: true);

            PlayerInput merged = new PlayerInput().WithEdgesOf(earlier);
            PlayerInput switched = new PlayerInput(switchTo: WeaponId.SniperRifle).WithEdgesOf(earlier);

            Assert.True(merged.TriggerPressed && merged.Reload && merged.Resume);
            Assert.Equal(WeaponId.AssaultRifle, merged.SwitchTo);
            Assert.False(merged.TriggerHeld || merged.Zoom);
            Assert.Equal(WeaponId.SniperRifle, switched.SwitchTo);
        }

        [Fact]
        public void State_hash_depends_on_every_value_and_on_their_order()
        {
            var a = default(StateHash);
            var b = default(StateHash);
            var c = default(StateHash);
            ulong empty = a.Value;
            a.Add(1);
            a.Add(2f);
            b.Add(2f);
            b.Add(1);
            c.Add(1);
            c.Add(2f);

            Assert.NotEqual(empty, a.Value);
            Assert.NotEqual(a.Value, b.Value);
            Assert.Equal(a.Value, c.Value);
        }

        [Fact]
        public void State_hash_takes_reals_bit_for_bit()
        {
            var plus = default(StateHash);
            var minus = default(StateHash);
            var other = default(StateHash);
            plus.Add(new Vector3(0f, 1f, 2f));
            minus.Add(new Vector3(-0f, 1f, 2f));
            other.Add(new Quaternion(0f, 1f, 2f, 3f));
            other.Add(1.5);
            other.Add(true);
            other.Add(7u);
            other.Add(-9L);

            Assert.NotEqual(plus.Value, minus.Value);
            Assert.NotEqual(plus.Value, other.Value);
        }
    }
}
