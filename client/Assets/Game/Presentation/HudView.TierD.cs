using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Presentation
{
    /// <content>
    /// Éléments du niveau D (ADR 0016, points 6, 7, 9 et 11) : écran de premier lancement, bouton
    /// « Recentrer », jauge de ramassage au réticule, explication à la place du bouton d'escouade.
    /// L'icône « À couvert » et les raisons de pause suivent <see cref="HudModel"/> sans code propre.
    /// Recopie <see cref="HudModel.ShowRecenter"/>, <see cref="HudModel.ShowPickupGauge"/>,
    /// <see cref="HudModel.SquadAvailable"/> et <see cref="TierDIntro"/> ; aucune règle ici.
    /// Aux niveaux A, B et C, rien de ce fichier n'est visible.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </content>
    public sealed partial class HudView
    {
        private VisualElement _tierDIntro, _recenter, _pickupGauge, _pickupFill, _squadButton;
        private Label _squadUnavailable;
        private bool _recenterShown, _gaugeShown, _squadShown = true;
        private float _pickupShown = -1f;

        /// <summary>Bouton « Recentrer » du niveau D : ramène le cap courant face aux robots (branché par l'appli).</summary>
        public event Action RecenterRequested;

        /// <summary>Bouton « J'ai compris » de l'écran du niveau D : l'appli appelle <see cref="TierDIntro.Dismiss"/>.</summary>
        public event Action TierDIntroAccepted;

        /// <summary>Écran de premier lancement du niveau D (<see cref="TierDIntro.Visible"/>).</summary>
        public void ShowTierDIntro(bool shown) => Show(_tierDIntro, shown);

        private void BuildTierD(VisualElement root)
        {
            var recenter = new Button(() => RecenterRequested?.Invoke()) { text = _texts.Get(TextKey.HudRecenter) };
            recenter.style.position = Position.Absolute;
            recenter.style.top = 72f;
            recenter.style.left = Length.Percent(42f);
            _combat.Add(recenter);
            _recenter = recenter;
            Show(_recenter, false);

            // Jauge sous le réticule : se remplit pendant que le réticule reste sur un objet.
            _pickupGauge = Box(_combat, Panel);
            _pickupGauge.pickingMode = PickingMode.Ignore;
            _pickupGauge.style.position = Position.Absolute;
            _pickupGauge.style.left = Length.Percent(50f);
            _pickupGauge.style.top = Length.Percent(56f);
            _pickupGauge.style.width = 80f;
            _pickupGauge.style.height = 8f;
            _pickupGauge.style.translate = new Translate(-40f, 0f);
            Border(_pickupGauge, Color.white, 1f, 4f);
            _pickupFill = Box(_pickupGauge, ToColor(HudPalette.Accent));
            _pickupFill.pickingMode = PickingMode.Ignore;
            _pickupFill.style.height = Length.Percent(100f);
            Show(_pickupGauge, false);

            _tierDIntro = Modal(root, out Label intro);
            intro.text = TierDIntro.Text(_texts);
            _tierDIntro.Add(new Button(() => TierDIntroAccepted?.Invoke()) { text = _texts.Get(TextKey.TierDIntroAccept) });
        }

        /// <summary>Appelé par la construction des menus de la pause, juste après le bouton d'escouade.</summary>
        private void AddSquadUnavailable(VisualElement squadButton)
        {
            _squadButton = squadButton;
            _squadUnavailable = Plate(Text(_pause, TextKey.SquadUnavailableTierD));
            Show(_squadUnavailable, false);
        }

        /// <summary>Sans allocation : un style n'est touché que si sa valeur change.</summary>
        private void ApplyTierD(HudModel hud)
        {
            if (hud.ShowRecenter != _recenterShown)
            {
                _recenterShown = hud.ShowRecenter;
                Show(_recenter, _recenterShown);
            }

            if (hud.ShowPickupGauge != _gaugeShown)
            {
                _gaugeShown = hud.ShowPickupGauge;
                Show(_pickupGauge, _gaugeShown);
            }

            if (_gaugeShown && hud.PickupAimProgress != _pickupShown)
            {
                _pickupShown = hud.PickupAimProgress;
                _pickupFill.style.width = Length.Percent(_pickupShown * 100f);
            }

            if (_squadButton != null && hud.SquadAvailable != _squadShown)
            {
                _squadShown = hud.SquadAvailable;
                Show(_squadButton, _squadShown);
                Show(_squadUnavailable, !_squadShown);
            }
        }
    }
}
