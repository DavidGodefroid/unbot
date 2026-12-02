using System;
using Game.Core.Contracts;
using Game.Presentation;

namespace Game.App
{
    /// <summary>
    /// Message du niveau C (spec, section 4 : expérience dégradée, « message affiché au premier
    /// lancement ») : sur un appareil de niveau C, la première session affiche sur l'écran de scan
    /// ce que le niveau limite (<see cref="TextKey.TierLimited"/>). Le message est tenu pour lu dès
    /// que le combat commence, et ne revient plus sur cet appareil. Aux niveaux A et B, rien.
    /// </summary>
    public sealed class TierNotice
    {
        /// <summary>Clé du stockage : le message du niveau C a été montré.</summary>
        public const string SeenKey = "unbot.tier_c.notice_seen";

        private readonly IKeyValueStore _store;
        private bool _pending;

        /// <param name="store">Stockage persistant.</param>
        /// <param name="tier">Niveau d'appareil retenu pour cette session.</param>
        public TierNotice(IKeyValueStore store, DeviceTier tier)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _pending = tier == DeviceTier.C && !_store.TryRead(SeenKey, out _);
        }

        /// <summary>Le message est affiché à cette image.</summary>
        public bool Visible { get; private set; }

        /// <summary>À chaque image, après <c>GameSession.Tick</c>.</summary>
        /// <param name="screen">Panneau affiché par le HUD.</param>
        public void Update(HudScreen screen)
        {
            if (_pending && screen == HudScreen.Combat)
            {
                _pending = false;
                _store.Write(SeenKey, "1");
            }

            Visible = _pending && screen == HudScreen.Scan;
        }
    }
}
