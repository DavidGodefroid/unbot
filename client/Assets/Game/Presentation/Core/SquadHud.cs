using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.Presentation
{
    /// <summary>
    /// Ce que le HUD de combat lit en escouade à la place de <c>GameSimulation</c> (annexe C) : vie et
    /// statut d'après le serveur, armes du joueur, couverture locale, score de la série. Implémentée par
    /// <c>Game.App</c> sur la session d'escouade ; <see cref="HudModel.Squad"/> la branche.
    /// </summary>
    public interface ISquadHudSource
    {
        int Health { get; }

        int MaxHealth { get; }

        bool InCover { get; }

        WeaponId Weapon { get; }

        int Magazine { get; }

        /// <summary>Réserve de l'arme ; <c>null</c> : illimitée.</summary>
        int? Reserve { get; }

        bool IsReloading { get; }

        float SpreadDegrees { get; }

        long StreakScore { get; }

        float Multiplier { get; }

        /// <summary>Statut d'après le serveur (<c>DownedState</c>).</summary>
        PlayerStatus Status { get; }

        /// <summary>Secondes restantes à terre ; 0 sinon.</summary>
        float DownedSecondsRemaining { get; }

        /// <summary>Relève en cours par un coéquipier, de 0 à 1.</summary>
        float ReviveProgress { get; }
    }

    /// <summary>Un coéquipier à marquer, repère local.</summary>
    public readonly struct SquadMate
    {
        public SquadMate(uint seat, string displayName, Vector3 position, PlayerStatus status, float reviveProgress)
        {
            Seat = seat;
            DisplayName = displayName ?? string.Empty;
            Position = position;
            Status = status;
            ReviveProgress = reviveProgress;
        }

        public uint Seat { get; }

        public string DisplayName { get; }

        public Vector3 Position { get; }

        public PlayerStatus Status { get; }

        public float ReviveProgress { get; }
    }

    /// <summary>Marqueur d'un coéquipier : distance au sol, position à l'écran ou flèche au bord.</summary>
    public readonly struct SquadMateMarker
    {
        public SquadMateMarker(SquadMate mate, int distanceMeters, bool onScreen, Vector2 screen, Vector2 direction)
        {
            Mate = mate;
            DistanceMeters = distanceMeters;
            OnScreen = onScreen;
            Screen = screen;
            Direction = direction;
        }

        public SquadMate Mate { get; }

        public int DistanceMeters { get; }

        public bool OnScreen { get; }

        /// <summary>Coordonnées normalisées de -1 à 1, comme <see cref="PickupMarker.Screen"/>.</summary>
        public Vector2 Screen { get; }

        public Vector2 Direction { get; }

        /// <summary>« Robin · 4 m », ou « Joueur 2 à terre · relève 60 % ».</summary>
        public string Text(TextTable texts)
        {
            _ = texts ?? throw new ArgumentNullException(nameof(texts));
            string name = Mate.DisplayName.Length > 0 ? Mate.DisplayName : texts.Format(TextKey.SquadSeat, TextTable.Number(Mate.Seat));
            return Mate.Status == PlayerStatus.Downed
                ? texts.Format(TextKey.HudMateDowned, name, TextTable.Number((int)MathF.Round(Math.Clamp(Mate.ReviveProgress, 0f, 1f) * 100f)))
                : texts.Format(TextKey.HudMate, name, TextTable.Number(DistanceMeters));
        }
    }

    /// <summary>Marqueurs des coéquipiers en escouade (annexe C), placés comme ceux des objets.</summary>
    public sealed class SquadMarkers
    {
        private readonly PresentationSettings _settings;
        private readonly List<SquadMateMarker> _markers = new List<SquadMateMarker>();

        public SquadMarkers(PresentationSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public IReadOnlyList<SquadMateMarker> Markers => _markers;

        /// <summary>À chaque image : les coéquipiers vus de la caméra.</summary>
        public void Update(IReadOnlyList<SquadMate> mates, Vector3 eye, Quaternion rotation, ViewFrustum frustum)
        {
            _ = mates ?? throw new ArgumentNullException(nameof(mates));
            _markers.Clear();
            for (int i = 0; i < mates.Count; i++)
            {
                Vector3 position = mates[i].Position;
                int distance = (int)MathF.Round(Vector2.Distance(new Vector2(eye.X, eye.Z), new Vector2(position.X, position.Z)));
                bool onScreen = ScreenProjection.TryProject(eye, rotation, frustum, position, out Vector2 screen);
                EdgeArrow arrow = onScreen ? default : ScreenProjection.ArrowTo(eye, rotation, frustum, position, _settings.ArrowEdgeMargin);
                _markers.Add(new SquadMateMarker(mates[i], distance, onScreen, onScreen ? screen : arrow.Position, arrow.Direction));
            }
        }
    }
}
