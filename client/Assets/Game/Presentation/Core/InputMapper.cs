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
            bool zoomPressed = false,
            bool resumePressed = false)
        {
            FireDown = fireDown;
            FirePressedThisFrame = firePressedThisFrame;
            ReloadPressed = reloadPressed;
            SwitchTo = switchTo;
            ZoomPressed = zoomPressed;
            ResumePressed = resumePressed;
        }

        /// <summary>Le bouton de tir est enfoncé à la fin de l'image.</summary>
        public bool FireDown { get; }

        /// <summary>Le bouton de tir a été enfoncé pendant l'image, même s'il a été relâché avant sa
        /// fin (tape brève).</summary>
        public bool FirePressedThisFrame { get; }

        public bool ReloadPressed { get; }

        public WeaponId? SwitchTo { get; }

        /// <summary>Le bouton de zoom a été touché pendant l'image : bascule du zoom (jouable d'une main).</summary>
        public bool ZoomPressed { get; }

        public bool ResumePressed { get; }
    }

    /// <summary>
    /// Traduit les images de rendu (60 Hz ou autre) en entrées de pas de simulation (30 Hz). Les
    /// états tenus valent l'état de la dernière image ; chaque front (appui sur le tir, rechargement,
    /// changement d'arme, reprise) est remis une fois, au premier pas qui suit l'image où il a eu
    /// lieu : gardé tant qu'aucun pas ne passe, jamais répété sur les pas rattrapés d'une même image.
    /// Le zoom est une bascule : une touche l'active, la suivante le coupe ; changer d'arme ou perdre
    /// une arme qui zoome le coupe aussi.
    /// </summary>
    public sealed class InputMapper
    {
        private bool _fireDown;
        private bool _zoomOn;
        private bool _pressed;
        private bool _reload;
        private WeaponId? _switchTo;
        private bool _resume;

        /// <summary>Zoom basculé, remis à chaque pas tant qu'une touche ne le coupe pas.</summary>
        public bool ZoomOn => _zoomOn;

        /// <summary>Un front au moins attend un pas.</summary>
        public bool HasPendingEdges => _pressed || _reload || _switchTo.HasValue || _resume;

        /// <summary>Enregistre une image de rendu.</summary>
        /// <param name="raw">Boutons de l'image.</param>
        /// <param name="zoomAvailable">L'arme en main zoome ; sinon le zoom est coupé.</param>
        public void Frame(in RawInput raw, bool zoomAvailable = true)
        {
            _pressed |= raw.FirePressedThisFrame || (raw.FireDown && !_fireDown);
            _reload |= raw.ReloadPressed;
            _switchTo = raw.SwitchTo ?? _switchTo;
            _resume |= raw.ResumePressed;
            _fireDown = raw.FireDown;
            _zoomOn = zoomAvailable && !raw.SwitchTo.HasValue && (_zoomOn ^ raw.ZoomPressed);
        }

        /// <summary>Front de reprise venu d'ailleurs que les boutons lus par image (bouton
        /// « Reprendre » de l'écran de pause) : remis au prochain pas, comme les autres.</summary>
        public void PressResume() => _resume = true;

        /// <summary>Entrée du prochain pas : états tenus, plus les fronts en attente, qui sont consommés.</summary>
        public PlayerInput TakeStep()
        {
            var input = new PlayerInput(_fireDown, _pressed, _reload, _switchTo, _zoomOn, _resume);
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
