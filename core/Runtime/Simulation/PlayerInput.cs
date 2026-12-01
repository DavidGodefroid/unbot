using Game.Core.Combat;
using Game.Core.Contracts;

namespace Game.Core.Simulation
{
    /// <summary>
    /// Entrées du joueur pour un pas de simulation. Deux sortes de champs : les états tenus
    /// (<see cref="TriggerHeld"/>, <see cref="Zoom"/>), vrais tant que le bouton est enfoncé, et les
    /// fronts (<see cref="TriggerPressed"/>, <see cref="Reload"/>, <see cref="SwitchTo"/>,
    /// <see cref="Resume"/>), vrais pour le seul pas qui suit l'appui.
    /// </summary>
    public readonly struct PlayerInput
    {
        public PlayerInput(
            bool triggerHeld = false,
            bool triggerPressed = false,
            bool reload = false,
            WeaponId? switchTo = null,
            bool zoom = false,
            bool resume = false)
        {
            TriggerHeld = triggerHeld;
            TriggerPressed = triggerPressed;
            Reload = reload;
            SwitchTo = switchTo;
            Zoom = zoom;
            Resume = resume;
        }

        /// <summary>Le bouton de tir est enfoncé.</summary>
        public bool TriggerHeld { get; }

        /// <summary>Le bouton de tir vient d'être enfoncé.</summary>
        public bool TriggerPressed { get; }

        public bool Reload { get; }

        /// <summary>Arme demandée, ou <c>null</c> pour garder l'arme équipée.</summary>
        public WeaponId? SwitchTo { get; }

        public bool Zoom { get; }

        /// <summary>Reprise manuelle après une pause de sécurité (section 7).</summary>
        public bool Resume { get; }

        /// <summary>Vrai si un front au moins est levé.</summary>
        internal bool HasEdges => TriggerPressed || Reload || SwitchTo.HasValue || Resume;

        /// <summary>Les mêmes états tenus, sans aucun front : l'entrée des pas rattrapés après le premier.</summary>
        internal PlayerInput WithoutEdges()
        {
            return new PlayerInput(TriggerHeld, false, false, null, Zoom, false);
        }

        /// <summary>Cette entrée, plus les fronts de <paramref name="earlier"/> qu'aucun pas n'a encore
        /// consommés. Le changement d'arme le plus récent l'emporte.</summary>
        internal PlayerInput WithEdgesOf(in PlayerInput earlier)
        {
            return new PlayerInput(
                TriggerHeld,
                TriggerPressed || earlier.TriggerPressed,
                Reload || earlier.Reload,
                SwitchTo ?? earlier.SwitchTo,
                Zoom,
                Resume || earlier.Resume);
        }

        internal WeaponInput ToWeaponInput()
        {
            return new WeaponInput(TriggerHeld, TriggerPressed, Reload, SwitchTo, Zoom);
        }
    }
}
