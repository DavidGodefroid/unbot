using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Presentation
{
    /// <summary>
    /// HUD de M2 (complété en M3 par <c>HudView.Combat.cs</c>) et panneaux Avertissement, Permissions, Scan, Pause, Récupération, construits
    /// par code en UI Toolkit (annexe C). Recopie <see cref="HudModel"/> et
    /// <see cref="ThreatIndicators"/> ; tout texte vient de <see cref="TextTable"/>.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </summary>
    public sealed partial class HudView : MonoBehaviour
    {
        // Couleurs de HudPalette, vérifiées pour le contraste et les daltonismes (ColorVisionTests).
        private static readonly Color Panel = ToColor(HudPalette.Panel);
        private static readonly Color Red = ToColor(HudPalette.AimArrow);
        private readonly List<VisualElement> _arrows = new List<VisualElement>();
        private TextTable _texts;
        private float _textScale = 1f;
        private VisualElement _root, _combat, _reticle, _healthFill, _cover, _warning, _permission, _denied, _scan, _pause, _recovery;
        private Label _ammo, _score, _unrecorded, _reloading, _message, _scanText, _pauseText, _recoveryText, _tierNotice;
        private Button _resume;

        // Dernières valeurs recopiées : une chaîne n'est refaite que si elles changent.
        private const int WaitingText = int.MinValue;
        private float _health = -1f, _multiplier = -1f, _reticleSize = -1f;
        private int _magazine = -1, _reserve = -1, _messageShown = int.MaxValue, _scanShown = int.MaxValue, _recoverySeconds = -1;
        private long _streak = -1, _lastStreak = -1;
        private int _revive = -1;
        private bool _unlimited, _canResume = true, _lastUnrecorded;
        private string _weapon, _pauseKey = string.Empty, _resumeHint;

        public event Action AcceptWarning;
        public event Action ContinueCamera;
        public event Action OpenSettings;

        /// <summary>Bouton « Réglages » des écrans sans session (avertissement, permissions, caméra
        /// refusée, connexion) : Réglages, Compte, Confidentialité (ADR 0009 point 2).</summary>
        public event Action SettingsRequested;
        /// <summary>Bouton pause du HUD de combat.</summary>
        public event Action PauseToggled;

        /// <summary>Bouton « Reprendre » de l'écran de pause : un appui, quelle que soit la pause.</summary>
        public event Action ResumeRequested;

        public InputView Input { get; private set; }

        /// <param name="panelSettings">Réglages du panneau : de préférence un asset créé dans l'éditeur,
        /// qui porte le thème par défaut et donc une police.</param>
        /// <param name="textScale">Taille du texte (<see cref="PlayerSettings.TextScale"/>).</param>
        public static HudView Create(PanelSettings panelSettings, TextTable texts, float textScale = 1f)
        {
            var go = new GameObject("HUD");
            UIDocument document = go.AddComponent<UIDocument>();
            document.panelSettings = panelSettings;
            HudView view = go.AddComponent<HudView>();
            view._texts = texts;
            view._textScale = textScale;
            view.Build(document.rootVisualElement);
            return view;
        }

        public void ShowStage(bool warning, bool permission, bool denied)
        {
            Show(_warning, warning);
            Show(_permission, permission);
            Show(_denied, denied);
            Show(_combat, !warning && !permission && !denied);
        }

        /// <summary>Message du niveau C sur l'écran de scan (au premier lancement sur cet appareil).</summary>
        public void ShowTierNotice(bool shown) => Show(_tierNotice, shown);

        /// <summary>Consentement donné, monde AR pas encore prêt : l'écran de scan et sa consigne
        /// (pas de pourcentage : aucun sol n'est encore mesuré). Sans allocation après le premier appel.</summary>
        public void ShowWaitingForWorld()
        {
            Show(_combat, true);
            Show(_scan, true);
            Show(_pause, false);
            Show(_recovery, false);
            if (_scanShown != WaitingText)
            {
                _scanText.text = _texts.Get(TextKey.ScanTitle);
                _scanShown = WaitingText;
            }
        }

        /// <summary>Recopie les modèles. Une chaîne n'est reconstruite que si sa valeur a changé et
        /// que son panneau est affiché : une image ordinaire n'alloue rien.</summary>
        public void Apply(HudModel hud, ThreatIndicators threats)
        {
            PresentationMarkers.Hud.Begin();
            try
            {
                ApplyCore(hud, threats);
            }
            finally
            {
                PresentationMarkers.Hud.End();
            }
        }

        private void ApplyCore(HudModel hud, ThreatIndicators threats)
        {
            bool scan = hud.Screen == HudScreen.Scan;
            bool pause = hud.Screen == HudScreen.Pause;
            bool recovery = hud.Screen == HudScreen.Recovery;
            Show(_scan, scan);
            Show(_pause, pause);
            Show(_recovery, recovery);

            if (hud.HealthFraction != _health)
            {
                _health = hud.HealthFraction;
                _healthFill.style.width = Length.Percent(_health * 100f);
            }

            Show(_cover, hud.InCover);
            if (hud.Magazine != _magazine || hud.Reserve != _reserve || hud.ReserveUnlimited != _unlimited || !ReferenceEquals(hud.WeaponKey, _weapon))
            {
                (_magazine, _reserve, _unlimited, _weapon) = (hud.Magazine, hud.Reserve, hud.ReserveUnlimited, hud.WeaponKey);
                _ammo.text = hud.AmmoText(_texts) + "  " + _texts.Get(hud.WeaponKey);
            }

            Show(_reloading, hud.IsReloading);
            if (hud.StreakScore != _streak || hud.Multiplier != _multiplier)
            {
                (_streak, _multiplier) = (hud.StreakScore, hud.Multiplier);
                _score.text = TextTable.Number(_streak) + "  " + hud.MultiplierText(_texts);
            }

            Show(_unrecorded, hud.ScoreUnrecorded);
            float size = hud.ReticleRadius * _root.layout.height;
            if (size != _reticleSize)
            {
                _reticleSize = size;
                _reticle.style.width = size * 2f;
                _reticle.style.height = size * 2f;
                _reticle.style.translate = new Translate(-size, -size);
            }

            int message = hud.NoRoom ? -1 : hud.BreakReminder ? hud.BreakReminderMinutes : 0;
            if (message != _messageShown)
            {
                _messageShown = message;
                _message.text = message == -1 ? _texts.Get(TextKey.HudNoRoom)
                    : message != 0 ? _texts.Format(TextKey.HudBreakReminder, TextTable.Number(message))
                    : string.Empty;
                Show(_message, message != 0);
            }

            int percent = Mathf.RoundToInt(hud.ScanAreaFraction * 100f);
            int scanShown = hud.ScanHint ? -1 - percent : percent;
            if (scan && scanShown != _scanShown)
            {
                _scanShown = scanShown;
                _scanText.text = _texts.Get(hud.ScanHint ? TextKey.ScanHint : TextKey.ScanTitle) + "\n" + TextTable.Number(percent) + " %";
            }

            if (pause && (!ReferenceEquals(hud.PauseReasonKey, _pauseKey) || !ReferenceEquals(hud.ResumeHintKey, _resumeHint)))
            {
                (_pauseKey, _resumeHint) = (hud.PauseReasonKey, hud.ResumeHintKey);
                _pauseText.text = _texts.Get(TextKey.PauseTitle) + (_pauseKey == null ? string.Empty : "\n" + _texts.Get(_pauseKey))
                    + (_resumeHint == null ? string.Empty : "\n" + _texts.Get(_resumeHint));
            }

            if (hud.CanResume != _canResume)
            {
                _canResume = hud.CanResume;
                _resume.SetEnabled(_canResume);
            }

            // Compte à rebours, score, titre (à terre en escouade) et relève : refait quand l'un change.
            int revive = Mathf.RoundToInt(hud.ReviveProgress * 100f) + (ReferenceEquals(hud.RecoveryTitleKey, TextKey.RecoveryTitle) ? 0 : 1000);
            if (recovery && (hud.RecoverySeconds != _recoverySeconds || hud.LastStreakScore != _lastStreak || hud.LastStreakUnrecorded != _lastUnrecorded || revive != _revive))
            {
                (_recoverySeconds, _lastStreak, _lastUnrecorded, _revive) = (hud.RecoverySeconds, hud.LastStreakScore, hud.LastStreakUnrecorded, revive);
                _recoveryText.text = hud.RecoveryText(_texts);
            }

            ApplyArrows(threats.Arrows);
            ApplyTierD(hud);
        }

        private void ApplyArrows(IReadOnlyList<ThreatArrow> arrows)
        {
            while (_arrows.Count < arrows.Count)
            {
                // Contour noir opaque (HudPalette.ArrowOutline), puis le fond de l'élément (liseré
                // blanc d'une flèche de visée), puis le remplissage, enfant inséré de la même épaisseur.
                var arrow = Box(_combat, Color.white);
                arrow.style.position = Position.Absolute;
                arrow.style.width = 34f;
                arrow.style.height = 12f;
                arrow.pickingMode = PickingMode.Ignore;
                Border(arrow, ToColor(HudPalette.ArrowOutline), HudPalette.ArrowOutlineWidth, 0f);
                VisualElement fill = Box(arrow, Color.white);
                fill.pickingMode = PickingMode.Ignore;
                fill.style.position = Position.Absolute;
                fill.style.left = fill.style.top = fill.style.right = fill.style.bottom = HudPalette.ArrowOutlineWidth;
                _arrows.Add(arrow);
            }

            for (int i = 0; i < _arrows.Count; i++)
            {
                Show(_arrows[i], i < arrows.Count);
                if (i < arrows.Count)
                {
                    ThreatArrow a = arrows[i];
                    VisualElement e = _arrows[i];
                    e.style.left = Length.Percent((a.Arrow.Position.X + 1f) * 50f);
                    e.style.top = Length.Percent((1f - a.Arrow.Position.Y) * 50f);
                    e.style.translate = new Translate(-17f, -6f);
                    // Angle trigonométrique ; l'axe y de l'interface descend.
                    e.style.rotate = new Rotate(Angle.Degrees(-a.Arrow.AngleDegrees));
                    bool aiming = a.Kind != ThreatArrowKind.Damage;
                    e.style.backgroundColor = aiming ? ToColor(HudPalette.AimArrowInnerOutline) : Color.white;
                    e[0].style.backgroundColor = aiming ? Red : Color.white;
                    // Flèches de visée toujours opaques, contours compris (contrastes de ColorVisionTests) :
                    // la force se lit à la taille. Dans le cadre, le laser se voit : la marque du bord
                    // reste petite. Seule la flèche de dégât s'efface, avec le temps.
                    float size = a.Kind == ThreatArrowKind.Aiming ? 0.75f + (0.25f * a.Strength)
                        : a.Kind == ThreatArrowKind.AimingInView ? 0.6f + (0.2f * a.Strength) : 1f;
                    e.style.scale = new Scale(new Vector2(size, size));
                    e.style.opacity = aiming ? 1f : a.Strength;
                }
            }
        }

        private void Build(VisualElement root)
        {
            _root = root;
            root.pickingMode = PickingMode.Ignore;
            // Hérité par les boutons du HUD, qui n'ont pas de taille propre.
            root.style.fontSize = 18f * _textScale;
            _combat = Layer(root);
            _reticle = Box(_combat, Color.clear);
            _reticle.style.position = Position.Absolute;
            _reticle.style.left = Length.Percent(50f);
            _reticle.style.top = Length.Percent(50f);
            Border(_reticle, Color.white, 2f, 999f);

            var health = Corner(_combat, top: true, left: true);
            var bar = Box(health, Panel);
            bar.style.width = 160f;
            bar.style.height = 14f;
            _healthFill = Box(bar, ToColor(HudPalette.HealthFill));
            _healthFill.style.height = Length.Percent(100f);
            _cover = Text(health, TextKey.HudInCover);
            _score = Text(Corner(_combat, top: true, left: false), string.Empty);
            _unrecorded = Text(_score.parent, TextKey.HudUnrecorded);
            var pause = new Button(() => PauseToggled?.Invoke()) { text = _texts.Get(TextKey.HudPause) };
            pause.style.position = Position.Absolute;
            pause.style.top = 24f;
            pause.style.left = Length.Percent(45f);
            _combat.Add(pause);

            VisualElement thumb = _thumb = Corner(_combat, top: false, left: false);
            _reloading = Text(thumb, TextKey.HudReloading);
            _ammo = Text(thumb, string.Empty);
            // Rechargement : bouton à action ; tir : élément simple, pas un Button (voir InputView).
            thumb.Add(new Button(() => Input.PressReload()) { text = _texts.Get(TextKey.HudReload) });
            var fire = Box(thumb, ToColor(HudPalette.Accent));
            fire.style.width = 120f;
            fire.style.height = 120f;
            Border(fire, Color.white, 3f, 60f);
            Label fireLabel = Text(fire, TextKey.HudFire);
            fireLabel.pickingMode = PickingMode.Ignore;
            fireLabel.style.color = ToColor(HudPalette.TextOnAccent);
            Input = new InputView(fire);

            _message = Plate(Text(_combat, string.Empty));
            _message.style.position = Position.Absolute;
            _message.style.top = Length.Percent(30f);

            _scan = Modal(root, out _scanText);
            _scan.style.backgroundColor = Color.clear;
            _scan.pickingMode = PickingMode.Ignore;
            _scan.style.justifyContent = Justify.FlexEnd;
            // Sur l'image de la caméra : sur une plaque, comme les autres messages.
            _tierNotice = Plate(Text(_scan, TextKey.TierLimited));
            _tierNotice.style.unityTextAlign = TextAnchor.MiddleCenter;
            Show(_tierNotice, false);
            _pause = Modal(root, out _pauseText);
            _resume = new Button(() => ResumeRequested?.Invoke()) { text = _texts.Get(TextKey.PauseResume) };
            _pause.Add(_resume);
            _recovery = Modal(root, out _recoveryText);
            _warning = Modal(root, out Label warning);
            // Les quatre règles de la section 7 et la mention de brouillon (SafetyWarning).
            warning.text = SafetyWarning.Text(_texts);
            _warning.Add(new Button(() => AcceptWarning?.Invoke()) { text = _texts.Get(TextKey.WarningAccept) });
            _permission = Modal(root, out Label permission);
            permission.text = _texts.Get(TextKey.PermissionTitle) + "\n\n" + _texts.Get(TextKey.PermissionCameraExplain);
            _permission.Add(new Button(() => ContinueCamera?.Invoke()) { text = _texts.Get(TextKey.PermissionContinue) });
            _denied = Modal(root, out Label denied);
            denied.text = _texts.Get(TextKey.PermissionCameraDenied);
            _denied.Add(new Button(() => OpenSettings?.Invoke()) { text = _texts.Get(TextKey.PermissionOpenSettings) });
            foreach (VisualElement modal in new[] { _warning, _permission, _denied })
            {
                modal.Add(SettingsButton());
            }

            BuildCombat(root, _score);
            BuildTierD(root);
            ShowStage(false, false, false);
        }

        /// <summary>Réglages du jeu, pas ceux du système (<see cref="OpenSettings"/>).</summary>
        private Button SettingsButton() => new Button(() => SettingsRequested?.Invoke()) { text = _texts.Get(TextKey.SettingsTitle) };

        private static void Show(VisualElement element, bool visible) => element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;

        private static VisualElement Layer(VisualElement parent)
        {
            var layer = new VisualElement { pickingMode = PickingMode.Ignore };
            layer.style.position = Position.Absolute;
            layer.style.left = 0f;
            layer.style.top = 0f;
            layer.style.right = 0f;
            layer.style.bottom = 0f;
            parent.Add(layer);
            return layer;
        }

        private static VisualElement Box(VisualElement parent, Color color)
        {
            var box = new VisualElement();
            box.style.backgroundColor = color;
            parent.Add(box);
            return box;
        }

        private static void Border(VisualElement e, Color color, float width, float radius)
        {
            e.style.borderTopWidth = e.style.borderBottomWidth = e.style.borderLeftWidth = e.style.borderRightWidth = width;
            e.style.borderTopColor = e.style.borderBottomColor = e.style.borderLeftColor = e.style.borderRightColor = color;
            e.style.borderTopLeftRadius = e.style.borderTopRightRadius = e.style.borderBottomLeftRadius = e.style.borderBottomRightRadius = radius;
        }

        private static VisualElement Corner(VisualElement parent, bool top, bool left)
        {
            var corner = new VisualElement { pickingMode = PickingMode.Ignore };
            corner.style.position = Position.Absolute;
            corner.style.alignItems = left ? Align.FlexStart : Align.FlexEnd;
            if (top) { corner.style.top = 24f; } else { corner.style.bottom = 32f; }
            if (left) { corner.style.left = 16f; } else { corner.style.right = 16f; }
            // Plaque sombre : le texte blanc reste lisible devant un mur blanc (HudPalette.Panel).
            corner.style.backgroundColor = Panel;
            corner.style.paddingLeft = corner.style.paddingRight = corner.style.paddingTop = corner.style.paddingBottom = 6f;
            parent.Add(corner);
            return corner;
        }

        /// <param name="key">Clé de <see cref="TextKey"/>, ou vide pour un texte rempli plus tard.</param>
        private Label Text(VisualElement parent, string key)
        {
            // Clé vérifiée : une clé inconnue lève une exception au lieu de s'afficher.
            var label = new Label(key.Length == 0 ? string.Empty : _texts.Require(key)) { pickingMode = PickingMode.Ignore };
            label.style.color = Color.white;
            label.style.fontSize = 18f * _textScale;
            label.style.whiteSpace = WhiteSpace.Normal;
            parent.Add(label);
            return label;
        }

        private static Color ToColor(Rgba c) => new Color(c.R, c.G, c.B, c.A);

        /// <summary>Fond sombre sous un texte posé directement sur l'image de la caméra.</summary>
        private static Label Plate(Label label)
        {
            label.style.backgroundColor = Panel;
            label.style.paddingLeft = label.style.paddingRight = 8f;
            label.style.paddingTop = label.style.paddingBottom = 4f;
            return label;
        }

        private VisualElement Modal(VisualElement root, out Label text)
        {
            VisualElement modal = Layer(root);
            modal.pickingMode = PickingMode.Position;
            modal.style.backgroundColor = Panel;
            modal.style.justifyContent = Justify.Center;
            modal.style.alignItems = Align.Center;
            text = Plate(Text(modal, string.Empty));
            text.style.unityTextAlign = TextAnchor.MiddleCenter;
            Show(modal, false);
            return modal;
        }
    }
}
