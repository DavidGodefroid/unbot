using Game.Core.Contracts;
using Game.Core.Simulation;

namespace Game.Presentation
{
    /// <summary>État brut des boutons à l'écran pour une image de rendu, tel que la vue le lit.</summary>
    public readonly struct RawInput
    {
        public RawInput(
            bool fireDown = false,
            bool firePressedThisFrame = false,
            bool reloadPressed = false,
            WeaponId? switchTo = null,
            bool zoomDown = false,
            bool resumePressed = false)
        {
            FireDown = fireDown;
            FirePressedThisFrame = firePressedThisFrame;
            ReloadPressed = reloadPressed;
            SwitchTo = switchTo;
            ZoomDown = zoomDown;
            ResumePressed = resumePressed;
        }

        /// <summary>Le bouton de tir est enfoncé à la fin de l'image.</summary>
        public bool FireDown { get; }

        /// <summary>Le bouton de tir a été enfoncé pendant l'image, même s'il a été relâché avant sa
        /// fin (tape brève).</summary>
        public bool FirePressedThisFrame { get; }

        public bool ReloadPressed { get; }

        public WeaponId? SwitchTo { get; }

        public bool ZoomDown { get; }

        public bool ResumePressed { get; }
    }

    /// <summary>
    /// Traduit les images de rendu (60 Hz ou autre) en entrées de pas de simulation (30 Hz). Les
    /// états tenus valent l'état de la dernière image ; chaque front (appui sur le tir, rechargement,
    /// changement d'arme, reprise) est remis une fois, au premier pas qui suit l'image où il a eu
    /// lieu : gardé tant qu'aucun pas ne passe, jamais répété sur les pas rattrapés d'une même image.
    /// </summary>
    public sealed class InputMapper
    {
        private bool _fireDown;
        private bool _zoomDown;
        private bool _pressed;
        private bool _reload;
        private WeaponId? _switchTo;
        private bool _resume;

        /// <summary>Un front au moins attend un pas.</summary>
        public bool HasPendingEdges => _pressed || _reload || _switchTo.HasValue || _resume;

        /// <summary>Enregistre une image de rendu.</summary>
        public void Frame(in RawInput raw)
        {
            _pressed |= raw.FirePressedThisFrame || (raw.FireDown && !_fireDown);
            _reload |= raw.ReloadPressed;
            _switchTo = raw.SwitchTo ?? _switchTo;
            _resume |= raw.ResumePressed;
            _fireDown = raw.FireDown;
            _zoomDown = raw.ZoomDown;
        }

        /// <summary>Front de reprise venu d'ailleurs que les boutons lus par image (bouton
        /// « Reprendre » de l'écran de pause) : remis au prochain pas, comme les autres.</summary>
        public void PressResume() => _resume = true;

        /// <summary>Entrée du prochain pas : états tenus, plus les fronts en attente, qui sont consommés.</summary>
        public PlayerInput TakeStep()
        {
            var input = new PlayerInput(_fireDown, _pressed, _reload, _switchTo, _zoomDown, _resume);
            ClearEdges();
            return input;
        }

        /// <summary>Oublie les fronts en attente (pause du joueur, changement d'écran).</summary>
        public void ClearEdges()
        {
            _pressed = false;
            _reload = false;
            _switchTo = null;
            _resume = false;
        }
    }
}
