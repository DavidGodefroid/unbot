using System;
using Game.Core.Contracts;
using NUnit.Framework;
using UnityEngine.UIElements;

namespace Game.Presentation.Tests
{
    /// <summary>Boutons du HUD : tir et zoom sont des éléments simples, armes et rechargement des
    /// boutons à action. ÉCRIT SANS ÉDITEUR, NON COMPILÉ (CI client.yml).</summary>
    public sealed class InputViewEditModeTests
    {
        [Test]
        public void A_Button_is_refused_where_a_pointer_down_callback_is_needed()
        {
            // Le Clickable du Button arrêterait l'appui avant le rappel (Clickable.ProcessDownEvent).
            Assert.Throws<ArgumentException>(() => new InputView(new Button()));
            var input = new InputView(new VisualElement());
            Assert.Throws<ArgumentException>(() => input.AddZoomToggle(new Button(() => { })));
        }

        [Test]
        public void Weapon_and_reload_actions_reach_the_next_frame_once()
        {
            var input = new InputView(new VisualElement());
            input.PressReload();
            input.RequestWeapon(WeaponId.SniperRifle);
            RawInput frame = input.Read();
            Assert.IsTrue(frame.ReloadPressed);
            Assert.AreEqual(WeaponId.SniperRifle, frame.SwitchTo);
            RawInput next = input.Read();
            Assert.IsFalse(next.ReloadPressed);
            Assert.IsNull(next.SwitchTo);
        }
    }
}
