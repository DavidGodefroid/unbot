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
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </summary>
    public sealed class InputView
    {
        private bool _fireDown;
        private bool _firePressed;
        private bool _reloadPressed;
        private bool _zoomDown;
        private WeaponId? _switchTo;

        public InputView(VisualElement fire, VisualElement reload)
        {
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
            reload.RegisterCallback<PointerDownEvent>(_ => _reloadPressed = true);
        }

        /// <summary>Case du sélecteur d'armes : un appui demande l'arme.</summary>
        public void AddWeapon(VisualElement slot, WeaponId weapon)
        {
            slot.RegisterCallback<PointerDownEvent>(_ => _switchTo = weapon);
        }

        /// <summary>Bouton de zoom du fusil de précision : actif tant qu'il est tenu.</summary>
        public void AddZoom(VisualElement zoom)
        {
            zoom.RegisterCallback<PointerDownEvent>(e =>
            {
                _zoomDown = true;
                zoom.CapturePointer(e.pointerId);
            });
            zoom.RegisterCallback<PointerUpEvent>(e =>
            {
                _zoomDown = false;
                zoom.ReleasePointer(e.pointerId);
            });
            zoom.RegisterCallback<PointerCancelEvent>(_ => _zoomDown = false);
        }

        /// <summary>Lit l'image écoulée et remet à zéro les appuis de l'image.</summary>
        public RawInput Read()
        {
            // La reprise ne passe pas par ici : GameSession.Resume (bouton « Reprendre »).
            var raw = new RawInput(_fireDown, _firePressed, _reloadPressed, _switchTo, _zoomDown);
            _firePressed = false;
            _reloadPressed = false;
            _switchTo = null;
            return raw;
        }
    }
}
