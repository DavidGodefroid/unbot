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

        /// <summary>Lit l'image écoulée et remet à zéro les appuis de l'image.</summary>
        public RawInput Read()
        {
            // La reprise ne passe pas par ici : GameSession.Resume (bouton « Reprendre »).
            var raw = new RawInput(_fireDown, _firePressed, _reloadPressed);
            _firePressed = false;
            _reloadPressed = false;
            return raw;
        }
    }
}
