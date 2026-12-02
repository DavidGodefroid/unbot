using System;
using Game.Core.Contracts;
using UnityEngine.UIElements;

namespace Game.Presentation
{
    /// <summary>
    /// Boutons tactiles du HUD → <see cref="RawInput"/> d'une image. Les appuis arrivent par les
    /// événements de pointeur de UI Toolkit, que le paquet Input System alimente (Input System
    /// 1.19.0 : <c>InputSystemProvider</c> appelle <c>EventProvider.SetInputSystemProvider</c>
    /// quand <c>ENABLE_INPUT_SYSTEM</c> est défini, c'est-à-dire avec « Active Input Handling » =
    /// Input System). Aucune règle ici : les fronts sont l'affaire d'<see cref="InputMapper"/>.
    /// <para>
    /// Deux familles de boutons. Ceux qui agissent au relâché (armes, rechargement) sont des
    /// <see cref="Button"/> à action : la vue appelle <see cref="PressReload"/> ou
    /// <see cref="RequestWeapon"/> depuis cette action. Ceux qui agissent à l'appui (tir, zoom) sont
    /// de simples <see cref="VisualElement"/>, JAMAIS des <see cref="Button"/> : le
    /// <c>Clickable</c> qu'attache tout constructeur de <see cref="Button"/> appelle
    /// <c>StopImmediatePropagation</c> dans <c>ProcessDownEvent</c>, et un rappel
    /// <c>PointerDownEvent</c> enregistré après lui n'est jamais appelé (UnityCsReference 6000.3.29f1 :
    /// <c>Modules/UIElements/Core/Clickable.cs</c> l. 316-345, <c>Controls/Button.cs</c> l. 331-360,
    /// <c>Events/EventCallbackRegistry.cs</c> l. 305).
    /// </para>
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </summary>
    public sealed class InputView
    {
        private bool _fireDown;
        private bool _firePressed;
        private bool _reloadPressed;
        private bool _zoomPressed;
        private WeaponId? _switchTo;

        /// <param name="fire">Bouton de tir : un élément simple, tenu pour tirer en rafale.</param>
        public InputView(VisualElement fire)
        {
            RequirePlain(fire);
            fire.RegisterCallback<PointerDownEvent>(e =>
            {
                _fireDown = true;
                _firePressed = true;
                fire.CapturePointer(e.pointerId);
            });
            fire.RegisterCallback<PointerUpEvent>(e =>
            {
                _fireDown = false;
                fire.ReleasePointer(e.pointerId);
            });
            fire.RegisterCallback<PointerCancelEvent>(_ => _fireDown = false);
        }

        /// <summary>Bouton de zoom du fusil de précision : un élément simple ; chaque appui bascule le zoom.</summary>
        public void AddZoomToggle(VisualElement zoom)
        {
            RequirePlain(zoom);
            zoom.RegisterCallback<PointerDownEvent>(_ => _zoomPressed = true);
        }

        /// <summary>Action du bouton de rechargement.</summary>
        public void PressReload() => _reloadPressed = true;

        /// <summary>Action d'une case du sélecteur d'armes.</summary>
        public void RequestWeapon(WeaponId weapon) => _switchTo = weapon;

        /// <summary>Lit l'image écoulée et remet à zéro les appuis de l'image.</summary>
        public RawInput Read()
        {
            // La reprise ne passe pas par ici : GameSession.Resume (bouton « Reprendre »).
            var raw = new RawInput(_fireDown, _firePressed, _reloadPressed, _switchTo, _zoomPressed);
            _firePressed = false;
            _reloadPressed = false;
            _zoomPressed = false;
            _switchTo = null;
            return raw;
        }

        private static void RequirePlain(VisualElement element)
        {
            if (element is Button)
            {
                // Son Clickable arrêterait l'appui avant nos rappels (voir le résumé de la classe).
                throw new ArgumentException(nameof(Button), nameof(element));
            }

            _ = element ?? throw new ArgumentNullException(nameof(element));
        }
    }
}
