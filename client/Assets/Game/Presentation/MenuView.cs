using System;
using Game.Core.Contracts;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Presentation
{
    /// <summary>Modèles des écrans de menu, fournis par <c>Game.App</c>.</summary>
    public sealed class MenuModels
    {
        public ProfileScreen Profile { get; set; }

        public LeaderboardScreen Leaderboards { get; set; }

        public SettingsScreen Settings { get; set; }

        public AccountScreen Account { get; set; }

        /// <summary>Menace de la zone, lue à l'ouverture de l'écran.</summary>
        public Func<ZoneInfo> Zone { get; set; }

        /// <summary>Écran Escouade ; nul tant qu'aucun backend n'existe.</summary>
        public SquadScreen Squad { get; set; }

        /// <summary>Niveau d'appareil de la session : la même instance que <see cref="HudModel.TierState"/>.</summary>
        public TierState Tier { get; set; } = new TierState();

        /// <summary>Cellule du joueur pour <c>rpc_create_squad</c> (vide sans localisation).</summary>
        public Func<string> Cell { get; set; } = () => string.Empty;
    }

    /// <summary>
    /// Écrans de menu de l'annexe C, construits par code en UI Toolkit par-dessus l'écran de pause :
    /// titre, contenu défilant, bouton Retour. Le contenu n'est refait que quand l'écran ou son
    /// modèle change. Tout texte vient de <see cref="TextTable"/>.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </summary>
    public sealed class MenuView
    {
        private readonly TextTable _texts;
        private readonly MenuModels _models;
        private readonly VisualElement _panel;
        private readonly Label _title;
        private readonly ScrollView _content;
        private ScreenId _shown = (ScreenId)(-1);
        private int _signature = int.MinValue;

        private readonly float _textScale;

        /// <param name="textScale">Taille du texte des réglages (<see cref="PlayerSettings.TextScale"/>).</param>
        public MenuView(VisualElement root, TextTable texts, MenuModels models, float textScale = 1f)
        {
            _textScale = textScale;
            _texts = texts ?? throw new ArgumentNullException(nameof(texts));
            _models = models ?? throw new ArgumentNullException(nameof(models));
            _panel = new VisualElement();
            _panel.style.position = Position.Absolute;
            _panel.style.left = _panel.style.right = _panel.style.top = _panel.style.bottom = 0f;
            _panel.style.backgroundColor = new Color(0.05f, 0.05f, 0.07f, 0.92f);
            _panel.style.paddingTop = 48f;
            // Hérité par les boutons, qui n'ont pas de taille propre.
            _panel.style.fontSize = 18f * textScale;
            _panel.style.paddingLeft = _panel.style.paddingRight = 16f;
            _title = Line(_panel, string.Empty, 24f);
            _content = new ScrollView(ScrollViewMode.Vertical);
            _content.style.flexGrow = 1f;
            _panel.Add(_content);
            _panel.Add(Choice(TextKey.MenuBack, () => BackRequested?.Invoke()));
            root.Add(_panel);
            _panel.style.display = DisplayStyle.None;
        }

        public event Action BackRequested;

        /// <summary>Compte supprimé : le joueur choisit de recommencer (nouveau compte).</summary>
        public event Action RestartRequested;

        /// <summary>Bouton vers un écran enfant (compte, confidentialité, licences, suppression).</summary>
        public event Action<ScreenId> OpenRequested;

        /// <summary>À chaque image : affiche l'écran courant, refait son contenu s'il a changé.</summary>
        public void Apply(ScreenId current)
        {
            _panel.style.display = current == ScreenId.None ? DisplayStyle.None : DisplayStyle.Flex;
            int signature = Signature(current);
            if (current == _shown && signature == _signature)
            {
                return;
            }

            (_shown, _signature) = (current, signature);
            _title.text = _texts.Get(ScreenNavigator.TitleKeyOf(current));
            _content.Clear();
            switch (current)
            {
                case ScreenId.Profile: BuildProfile(); break;
                case ScreenId.Leaderboards: BuildLeaderboards(); break;
                case ScreenId.Zone: BuildZone(); break;
                case ScreenId.Squad: BuildSquad(); break;
                case ScreenId.Settings: BuildSettings(); break;
                case ScreenId.Account: BuildAccount(); break;
                case ScreenId.DeleteAccount: BuildDeletion(); break;
                case ScreenId.Privacy: BuildPrivacy(); break;
                case ScreenId.Credits: BuildCredits(); break;
            }
        }

        private int Signature(ScreenId screen)
        {
            switch (screen)
            {
                case ScreenId.Profile: return _models.Profile.Version;
                case ScreenId.Leaderboards: return _models.Leaderboards.Version;
                case ScreenId.Account:
                case ScreenId.DeleteAccount:
                    return (_models.Account.IsBusy ? 1 : 0) + (31 * (_models.Account.MessageKey?.GetHashCode() ?? 0))
                        + (961 * (_models.Account.ExportContent?.GetHashCode() ?? 0));
                case ScreenId.Squad: return _models.Squad?.Version ?? 0;
                default: return 0;
            }
        }

        private void BuildProfile()
        {
            ProfileScreen p = _models.Profile;
            State(LoadStates.KeyOf(p.State));
            if (p.State == LoadState.Loading)
            {
                return;
            }

            Line(_content, _texts.Format(TextKey.ProfileLevel, TextTable.Number(p.Level)), 22f);
            Line(_content, p.XpToNextLevel < 0 ? _texts.Format(TextKey.ProfileXpMax, TextTable.Number(p.Xp))
                : _texts.Format(TextKey.ProfileXp, TextTable.Number(p.Xp), TextTable.Number(p.XpToNextLevel)));
            var bar = new VisualElement();
            bar.style.height = 10f;
            bar.style.backgroundColor = new Color(1f, 1f, 1f, 0.2f);
            var fill = new VisualElement();
            fill.style.height = Length.Percent(100f);
            fill.style.width = Length.Percent(p.LevelProgress * 100f);
            fill.style.backgroundColor = new Color(1f, 0.55f, 0.1f);
            bar.Add(fill);
            _content.Add(bar);
            foreach (ProfileWeapon weapon in p.Weapons)
            {
                Line(_content, _texts.Get(HudModel.WeaponKeyOf(weapon.Weapon)) + "  "
                    + (weapon.Unlocked ? string.Empty : _texts.Format(TextKey.HudLocked, TextTable.Number(weapon.UnlockLevel))));
            }

            Line(_content, _texts.Format(TextKey.ProfileBestStreak, TextTable.Number(p.BestStreak)));
            if (p.TotalKills >= 0)
            {
                Line(_content, _texts.Format(TextKey.ProfileTotalKills, TextTable.Number(p.TotalKills)));
            }

            if (p.ExcludedFromLeaderboards)
            {
                Line(_content, _texts.Get(TextKey.ProfileExcluded));
            }
        }

        private void BuildLeaderboards()
        {
            LeaderboardScreen board = _models.Leaderboards;
            var tabs = new VisualElement();
            tabs.style.flexDirection = FlexDirection.Row;
            foreach (LeaderboardKind kind in new[] { LeaderboardKind.Weekly, LeaderboardKind.BestStreak })
            {
                Button tab = Choice(LeaderboardScreen.KindKeyOf(kind), () => _ = board.SelectAsync(kind, default));
                tab.SetEnabled(kind != board.Kind);
                tabs.Add(tab);
            }

            _content.Add(tabs);
            State(LoadStates.KeyOf(board.State));
            Line(_content, board.Own == null ? _texts.Get(TextKey.LeaderboardsNotRanked)
                : _texts.Format(TextKey.LeaderboardsOwn, TextTable.Number(board.Own.Rank), TextTable.Number(board.Own.Score)));
            foreach (LeaderboardEntry entry in board.Entries)
            {
                // Le pseudonyme est une donnée du joueur, pas un texte de l'interface.
                Line(_content, _texts.Format(TextKey.LeaderboardsEntry, TextTable.Number(entry.Rank), entry.DisplayName, TextTable.Number(entry.Score)));
            }

            if (board.HasMore)
            {
                _content.Add(Choice(TextKey.LeaderboardsMore, () => _ = board.LoadMoreAsync(default)));
            }
        }

        private void BuildZone()
        {
            ZoneInfo zone = _models.Zone();
            Line(_content, _texts.Format(zone.MessageKey, TextTable.Number(zone.ThreatLevel)));
        }

        /// <summary>Écran Escouade (annexe C) : consigne, message, membres, actions de l'étape. Le QR
        /// lui-même est dessiné par <c>HostQrDisplay</c> (Game.AR), au-dessus de ce panneau.</summary>
        private void BuildSquad()
        {
            SquadScreen squad = _models.Squad;
            // Niveau D (ADR 0016, point 9) : l'explication seule, ni création ni jonction, que l'écran
            // vienne du bouton de la pause ou d'un lien ; sans backend (hors connexion, mode test M2),
            // le message hors connexion.
            string explanation = _models.Tier.SquadExplanationKey(squad != null);
            if (explanation != null)
            {
                Line(_content, _texts.Get(explanation));
                return;
            }

            Line(_content, _texts.Get(squad.StatusKey), 20f);
            if (squad.MessageKey.Length > 0)
            {
                Line(_content, _texts.Get(squad.MessageKey));
            }

            for (int i = 0; i < squad.Seats.Count; i++)
            {
                Line(_content, SquadScreen.SeatText(_texts, squad.Seats[i]));
            }

            switch (squad.Phase)
            {
                case SquadPhase.Idle when squad.EnteringLink:
                    var field = new TextField { multiline = false };
                    field.style.fontSize = 16f * _textScale;
                    _content.Add(field);
                    _content.Add(Choice(TextKey.SquadJoinLink, () => Changed(() => squad.SubmitLink(field.value))));
                    _content.Add(Choice(TextKey.MenuBack, () => Changed(squad.CloseLinkEntry)));
                    break;
                case SquadPhase.Idle:
                    _content.Add(Choice(TextKey.SquadCreate, () => _ = squad.CreateAsync(_models.Cell(), default)));
                    _content.Add(Choice(TextKey.SquadEnterLink, () => Changed(squad.OpenLinkEntry)));
                    break;
                case SquadPhase.Hosting:
                    _content.Add(Choice(squad.HostCodeButtonKey, () => Changed(squad.Resync)));
                    _content.Add(Choice(TextKey.SquadLeave, () => _ = squad.LeaveAsync(default)));
                    break;
                case SquadPhase.Aligning:
                case SquadPhase.Aligned:
                    _content.Add(Choice(TextKey.SquadResync, () => Changed(squad.Resync)));
                    _content.Add(Choice(TextKey.SquadLeave, () => _ = squad.LeaveAsync(default)));
                    break;
            }
        }

        private void BuildSettings()
        {
            SettingsScreen s = _models.Settings;
            var volume = new VisualElement();
            volume.style.flexDirection = FlexDirection.Row;
            volume.Add(new Button(() => Changed(() => s.SetVolume(s.Settings.Volume - SettingsScreen.VolumeStep))) { text = "−" });
            Line(volume, _texts.Format(TextKey.SettingsVolume, TextTable.Number(s.VolumePercent)));
            volume.Add(new Button(() => Changed(() => s.SetVolume(s.Settings.Volume + SettingsScreen.VolumeStep))) { text = "+" });
            _content.Add(volume);
            _content.Add(Labelled(TextKey.SettingsHaptics, s.Settings.Haptics ? TextKey.SettingsOn : TextKey.SettingsOff, () => Changed(s.ToggleHaptics)));
            _content.Add(Labelled(TextKey.SettingsLanguage, SettingsScreen.LanguageKeyOf(s.Settings.Language), () => Changed(s.NextLanguage)));
            _content.Add(Labelled(TextKey.SettingsHand, SettingsScreen.HandKeyOf(s.Settings.Hand), () => Changed(s.ToggleHand)));
            _content.Add(new Button(() => Changed(s.NextTextScale)) { text = _texts.Format(TextKey.SettingsTextSize, TextTable.Number(s.TextScalePercent)) });
            foreach (ScreenId child in new[] { ScreenId.Account, ScreenId.Privacy, ScreenId.Credits })
            {
                _content.Add(Choice(ScreenNavigator.TitleKeyOf(child), () => OpenRequested?.Invoke(child)));
            }
        }

        private void BuildAccount()
        {
            AccountScreen a = _models.Account;
            if (a.IsDeleted)
            {
                BuildDeletion();
                return;
            }

            _content.Add(Choice(TextKey.AccountLinkApple, () => _ = a.LinkAsync(AccountProvider.Apple, default), !a.IsBusy));
            _content.Add(Choice(TextKey.AccountLinkGoogle, () => _ = a.LinkAsync(AccountProvider.Google, default), !a.IsBusy));
            _content.Add(Choice(TextKey.AccountExport, () => _ = a.ExportAsync(default), !a.IsBusy));
            _content.Add(Choice(TextKey.AccountDelete, () =>
            {
                a.ArmDeletion();
                OpenRequested?.Invoke(ScreenId.DeleteAccount);
            }, !a.IsBusy));
            AccountMessage(a);
            if (a.ExportContent != null)
            {
                // Pas de feuille de partage sans code natif : le contenu s'affiche et se copie.
                _content.Add(Choice(TextKey.AccountCopy, () => Changed(() => a.CopyExport(text => GUIUtility.systemCopyBuffer = text)), !a.IsBusy));
                Line(_content, a.ExportContent, 12f);
            }
        }

        private void BuildDeletion()
        {
            AccountScreen a = _models.Account;
            if (a.IsDeleted)
            {
                // Rien ne repart seul : un nouveau compte n'est créé qu'au geste du joueur.
                AccountMessage(a);
                _content.Add(Choice(TextKey.AccountRestart, () => RestartRequested?.Invoke()));
                return;
            }

            Line(_content, _texts.Get(TextKey.DeleteWarning));
            _content.Add(Choice(TextKey.DeleteConfirm, () => _ = a.ConfirmDeletionAsync(default), !a.IsBusy));
            _content.Add(Choice(TextKey.DeleteCancel, () =>
            {
                a.DisarmDeletion();
                BackRequested?.Invoke();
            }, !a.IsBusy));
            AccountMessage(a);
        }

        private void BuildPrivacy()
        {
            Line(_content, _texts.Get(TextKey.LegalDraft));
            foreach (string key in new[] { TextKey.PrivacyCamera, TextKey.PrivacyLocation, TextKey.PrivacyServer, TextKey.PrivacyNoTracking, TextKey.PrivacyRights })
            {
                Line(_content, _texts.Get(key));
            }
        }

        private void BuildCredits()
        {
            foreach (CreditLine line in Credits.Lines)
            {
                // Noms propres et identifiants de licence : des données, non traduites.
                Line(_content, line.Component + " — " + line.License);
            }
        }

        private void AccountMessage(AccountScreen a)
        {
            if (a.MessageKey != null)
            {
                Line(_content, _texts.Format(a.MessageKey, a.ExportLocation ?? string.Empty));
            }
        }

        private void State(string key)
        {
            if (key != null)
            {
                Line(_content, _texts.Get(key));
            }
        }

        private void Changed(Action change)
        {
            change();
            _shown = (ScreenId)(-1);
        }

        private VisualElement Labelled(string labelKey, string valueKey, Action onClick)
        {
            // Clés vérifiées : une clé inconnue lève une exception au lieu de s'afficher.
            _ = _texts.Require(labelKey);
            return new Button(onClick) { text = _texts.Format(labelKey, _texts.Require(valueKey)) };
        }

        private Button Choice(string key, Action onClick, bool enabled = true)
        {
            // Clé vérifiée : une clé inconnue lève une exception au lieu de s'afficher.
            var button = new Button(onClick) { text = _texts.Require(key) };
            button.SetEnabled(enabled);
            return button;
        }

        /// <param name="text">Texte déjà traduit (TextTable) ou donnée du joueur, jamais un littéral.</param>
        private Label Line(VisualElement parent, string text, float size = 18f)
        {
            var label = new Label(text);
            label.style.color = Color.white;
            label.style.fontSize = size * _textScale;
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.marginBottom = 8f;
            parent.Add(label);
            return label;
        }
    }
}
