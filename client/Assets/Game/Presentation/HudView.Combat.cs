using System;
using System.Collections.Generic;
using Game.Core.Contracts;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Presentation
{
    /// <content>
    /// HUD complet de l'annexe C (M3) : sélecteur des trois armes, zoom, marqueurs d'objets avec leur
    /// distance, vague et entracte, messages brefs, meilleurs kills à l'écran de fin de série, menus
    /// de la pause, écran Démarrage, inversion gaucher. Recopie <see cref="CombatHud"/>,
    /// <see cref="StreakFeed"/> et <see cref="ConnectionScreen"/> ; une chaîne n'est refaite que si sa
    /// valeur change. ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </content>
    public sealed partial class HudView
    {
        private static readonly Color Accent = ToColor(HudPalette.Accent);
        private static readonly ScreenId[] PauseMenus = { ScreenId.Profile, ScreenId.Leaderboards, ScreenId.Zone, ScreenId.Squad, ScreenId.Settings };
        private readonly Button[] _weaponButtons = new Button[3];
        private readonly WeaponSlot[] _weaponShown = new WeaponSlot[3];
        private readonly bool[] _weaponFilled = new bool[3];
        private readonly List<Label> _markers = new List<Label>();
        private readonly int[] _markerShown = new int[64];
        private readonly List<Label> _mates = new List<Label>();
        private readonly List<int> _mateShown = new List<int>();
        private VisualElement _thumb, _connection, _connectionChoices, _retry, _update;
        private Label _wave, _toast, _recoveryKills, _connectionText;
        private VisualElement _zoom;
        private bool _zoomedShown;
        private WeaponId _equippedShown = (WeaponId)(-1);
        private int _waveShown = -1, _robotsShown = -1, _nextShown = -1, _toastShown = -1, _lastStreakShown = -1;
        private string _connectionKey;

        /// <summary>Bouton d'un écran de menu dans l'écran de pause.</summary>
        public event Action<ScreenId> MenuRequested;

        public event Action PlayOffline;

        /// <summary>Racine du document : les écrans de menu s'y ajoutent (<see cref="MenuView"/>).</summary>
        public VisualElement Root => _root;

        public event Action RetryConnection;

        /// <summary>Bouton « Mettre à jour » : fiche du store (<see cref="StoreLinks"/>).</summary>
        public event Action UpdateRequested;

        /// <summary>Commandes du pouce à gauche (gaucher) ou à droite (annexe C).</summary>
        public void SetControlsOnLeft(bool left)
        {
            _thumb.style.left = left ? new StyleLength(16f) : new StyleLength(StyleKeyword.Auto);
            _thumb.style.right = left ? new StyleLength(StyleKeyword.Auto) : new StyleLength(16f);
            _thumb.style.alignItems = left ? Align.FlexStart : Align.FlexEnd;
        }

        /// <summary>Écran Démarrage : connexion, puis offre du mode hors connexion.</summary>
        public void ShowConnection(ConnectionScreen connection)
        {
            bool shown = connection != null && !connection.IsResolved;
            Show(_connection, shown);
            if (shown && !ReferenceEquals(connection.MessageKey, _connectionKey))
            {
                _connectionKey = connection.MessageKey;
                _connectionText.text = _texts.Get(TextKey.AppName) + "\n\n" + _texts.Get(_connectionKey);
            }

            if (shown)
            {
                Show(_connectionChoices, connection.ShowsChoices);
                Show(_retry, connection.ShowsRetry);
                Show(_update, connection.ShowsUpdate);
            }
        }

        /// <param name="streak">Fil de la série ; nul en escouade.</param>
        public void ApplyCombat(CombatHud combat, StreakFeed streak)
        {
            PresentationMarkers.CombatHud.Begin();
            try
            {
                ApplyCombatCore(combat, streak);
            }
            finally
            {
                PresentationMarkers.CombatHud.End();
            }
        }

        private void ApplyCombatCore(CombatHud combat, StreakFeed streak)
        {
            for (int i = 0; i < _weaponButtons.Length; i++)
            {
                WeaponSlot slot = combat.Weapons[i];
                WeaponSlot shown = _weaponShown[i];
                if (!_weaponFilled[i] || slot.Access != shown.Access || slot.Magazine != shown.Magazine || slot.Reserve != shown.Reserve)
                {
                    (_weaponShown[i], _weaponFilled[i]) = (slot, true);
                    string state = slot.Access == WeaponAccess.Locked ? _texts.Format(TextKey.HudLocked, TextTable.Number(slot.UnlockLevel))
                        : slot.Access == WeaponAccess.Loaned ? _texts.Get(TextKey.HudLoaned)
                        : string.Empty;
                    _weaponButtons[i].text = _texts.Get(HudModel.WeaponKeyOf(slot.Weapon)) + "\n" + state;
                    _weaponButtons[i].SetEnabled(slot.Access != WeaponAccess.Locked);
                }
            }

            if (combat.Equipped != _equippedShown)
            {
                _equippedShown = combat.Equipped;
                for (int i = 0; i < _weaponButtons.Length; i++)
                {
                    _weaponButtons[i].style.borderBottomColor = (WeaponId)i == _equippedShown ? Accent : Color.clear;
                }
            }

            Show(_zoom, combat.ZoomAvailable);
            if (combat.Zoomed != _zoomedShown)
            {
                _zoomedShown = combat.Zoomed;
                _zoom.style.backgroundColor = _zoomedShown ? Accent : Panel;
            }

            ApplyMarkers(combat);
            int next = combat.NextWaveSeconds;
            if (combat.Wave != _waveShown || combat.RobotsLeft != _robotsShown || next != _nextShown)
            {
                (_waveShown, _robotsShown, _nextShown) = (combat.Wave, combat.RobotsLeft, next);
                _wave.text = next > 0 ? _texts.Format(TextKey.HudNextWave, TextTable.Number(next))
                    : combat.Wave > 0 ? _texts.Format(TextKey.HudWave, TextTable.Number(combat.Wave)) + "  " + _texts.Format(TextKey.HudRobotsLeft, TextTable.Number(combat.RobotsLeft))
                    : string.Empty;
            }

            // Escouade : pas de fil de série (messages brefs et meilleurs kills du solo).
            if (streak == null)
            {
                Show(_toast, false);
                return;
            }

            // Version : deux messages identiques de suite (même clé, même nombre, autre arme) se voient.
            if (streak.ToastVersion != _toastShown)
            {
                _toastShown = streak.ToastVersion;
                string key = streak.ToastKey;
                // {0} : l'arme si le message en nomme une, sinon le nombre ; {1} : le nombre.
                string first = streak.ToastWeaponKey != null ? _texts.Get(streak.ToastWeaponKey) : TextTable.Number(streak.ToastNumber);
                _toast.text = key == null ? string.Empty : _texts.Format(key, first, TextTable.Number(streak.ToastNumber));
                Show(_toast, key != null);
            }

            // Version : tout l'écran de fin de série (trois meilleurs kills, record révisé) se refait.
            if (streak.LastStreakVersion != _lastStreakShown || _recoveryKills.text.Length == 0)
            {
                _lastStreakShown = streak.LastStreakVersion;
                string record = StreakFeed.RecordKeyOf(streak.LastStreakRecord);
                string text = record != null ? _texts.Get(record) + "\n" : string.Empty;
                text += _texts.Get(TextKey.RecoveryBestKills);
                for (int i = 0; i < StreakFeed.TopKills && streak.LastStreakKills[i].Points > 0; i++)
                {
                    KillEntry kill = streak.LastStreakKills[i];
                    text += "\n" + _texts.Format(TextKey.RecoveryKill, _texts.Get(StreakFeed.RobotKeyOf(kill.Type)), TextTable.Number(kill.Points))
                        + (kill.WeakPoint ? " " + _texts.Get(TextKey.RecoveryWeakPoint) : string.Empty);
                }

                _recoveryKills.text = text;
            }
        }

        /// <summary>Escouade : marqueurs des coéquipiers et de leur relève (annexe C) ; une liste vide les cache.</summary>
        public void ApplySquadMarkers(IReadOnlyList<SquadMateMarker> markers)
        {
            while (_mates.Count < markers.Count)
            {
                Label mate = Plate(Text(_combat, string.Empty));
                mate.style.position = Position.Absolute;
                mate.style.translate = new Translate(Length.Percent(-50f), Length.Percent(-50f));
                _mates.Add(mate);
                _mateShown.Add(0);
            }

            for (int i = 0; i < _mates.Count; i++)
            {
                bool shown = i < markers.Count;
                Show(_mates[i], shown);
                if (!shown)
                {
                    continue;
                }

                SquadMateMarker m = markers[i];
                // Le texte n'est refait que s'il change : une image ordinaire n'alloue rien.
                int revive = (int)Math.Round(m.Mate.ReviveProgress * 100f);
                int key = HashCode.Combine(m.Mate.Seat, m.Mate.Status, m.Mate.Status == PlayerStatus.Downed ? revive : m.DistanceMeters, m.Mate.DisplayName);
                if (key != _mateShown[i])
                {
                    _mateShown[i] = key;
                    _mates[i].text = m.Text(_texts);
                }

                _mates[i].style.left = Length.Percent((m.Screen.X + 1f) * 50f);
                _mates[i].style.top = Length.Percent((1f - m.Screen.Y) * 50f);
                _mates[i].style.opacity = m.OnScreen ? 1f : 0.7f;
            }
        }

        private void ApplyMarkers(CombatHud combat)
        {
            while (_markers.Count < combat.MarkerCount && _markers.Count < _markerShown.Length)
            {
                Label marker = Text(_combat, string.Empty);
                marker.style.position = Position.Absolute;
                marker.style.translate = new Translate(Length.Percent(-50f), Length.Percent(-50f));
                _markers.Add(marker);
            }

            for (int i = 0; i < _markers.Count; i++)
            {
                bool shown = i < combat.MarkerCount;
                Show(_markers[i], shown);
                if (!shown)
                {
                    continue;
                }

                PickupMarker m = combat.Markers[i];
                int key = (m.DistanceMeters * 4) + (int)m.Type + 1; // 0 : jamais rempli
                if (key != _markerShown[i])
                {
                    _markerShown[i] = key;
                    string name = m.Type == PickupType.Medkit ? TextKey.HudPickupMedkit : m.Type == PickupType.AmmoCrate ? TextKey.HudPickupAmmo : TextKey.HudPickupWeapon;
                    _markers[i].text = _texts.Format(name, TextTable.Number(m.DistanceMeters));
                }

                _markers[i].style.left = Length.Percent((m.Screen.X + 1f) * 50f);
                _markers[i].style.top = Length.Percent((1f - m.Screen.Y) * 50f);
                _markers[i].style.opacity = m.OnScreen ? 1f : 0.7f;
            }
        }

        /// <summary>Appelé à la fin de <c>Build</c> : les éléments du HUD complet.</summary>
        private void BuildCombat(VisualElement root, Label score)
        {
            var weapons = new VisualElement { pickingMode = PickingMode.Ignore };
            weapons.style.flexDirection = FlexDirection.Row;
            _thumb.Insert(0, weapons);
            for (int i = 0; i < _weaponButtons.Length; i++)
            {
                var weapon = (WeaponId)i;
                // Bouton à action : un rappel PointerDownEvent ne serait jamais appelé (InputView).
                _weaponButtons[i] = new Button(() => Input.RequestWeapon(weapon)) { text = _texts.Get(HudModel.WeaponKeyOf(weapon)) };
                _weaponButtons[i].style.borderBottomWidth = 3f;
                weapons.Add(_weaponButtons[i]);
            }

            // Zoom : élément simple basculé à l'appui, comme le tir (une main suffit).
            _zoom = new VisualElement();
            _zoom.style.backgroundColor = Panel;
            _zoom.style.paddingLeft = _zoom.style.paddingRight = 12f;
            Border(_zoom, Color.white, 2f, 8f);
            _thumb.Insert(1, _zoom);
            Text(_zoom, TextKey.HudZoom);
            Input.AddZoomToggle(_zoom);

            _wave = Text(score.parent, string.Empty);
            // Texte blanc sur plaque : l'orange sur une image claire n'atteint pas 4,5:1.
            _toast = Plate(Text(_combat, string.Empty));
            _toast.style.position = Position.Absolute;
            _toast.style.top = Length.Percent(20f);
            _toast.style.alignSelf = Align.Center;
            _toast.style.borderBottomColor = Accent;
            _toast.style.borderBottomWidth = 3f;
            _recoveryKills = Text(_recovery, string.Empty);

            foreach (ScreenId screen in PauseMenus)
            {
                var button = new Button(() => MenuRequested?.Invoke(screen)) { text = _texts.Get(ScreenNavigator.TitleKeyOf(screen)) };
                _pause.Add(button);
                if (screen == ScreenId.Squad)
                {
                    AddSquadUnavailable(button);
                }
            }

            _connection = Modal(root, out _connectionText);
            _connectionChoices = new VisualElement();
            _connectionChoices.Add(new Button(() => PlayOffline?.Invoke()) { text = _texts.Get(TextKey.BootPlayOffline) });
            _retry = new Button(() => RetryConnection?.Invoke()) { text = _texts.Get(TextKey.BootRetry) };
            _connectionChoices.Add(_retry);
            _update = new Button(() => UpdateRequested?.Invoke()) { text = _texts.Get(TextKey.BootUpdate) };
            _update.SetEnabled(StoreLinks.For(Application.platform == RuntimePlatform.IPhonePlayer).Length > 0);
            _connectionChoices.Add(_update);
            _connection.Add(_connectionChoices);
            _connection.Add(SettingsButton());
        }
    }
}
