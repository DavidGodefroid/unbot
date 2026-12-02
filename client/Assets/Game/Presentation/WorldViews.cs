using System;
using System.Collections.Generic;
using Game.Core.Contracts;
using Game.Core.Spawning;
using UnityEngine;

namespace Game.Presentation
{
    /// <summary>
    /// Crée, place et détruit les vues des robots et des objets d'après les modèles d'affichage.
    /// Une image sans robot ni objet nouveau n'alloue rien. ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </summary>
    public sealed class WorldViews : MonoBehaviour
    {
        private readonly Dictionary<uint, RobotView> _robots = new Dictionary<uint, RobotView>();
        private readonly Dictionary<uint, Transform> _pickups = new Dictionary<uint, Transform>();
        private readonly HashSet<uint> _seen = new HashSet<uint>();
        private readonly List<uint> _gone = new List<uint>();

        /// <summary>Routage des sons, pour les pas mécaniques et l'atterrissage des robots ; muets tant
        /// qu'il est nul. Renseigné par <c>Game.App</c> avec le même routeur que la session.</summary>
        public FeedbackRouter Feedback { get; set; }

        public void Apply(
            IReadOnlyList<RobotDisplay> robots,
            IReadOnlyList<PickupEvent> pickups,
            float alpha,
            float deltaSeconds,
            Func<System.Numerics.Vector3, System.Numerics.Vector3> toScene)
        {
            PresentationMarkers.WorldViews.Begin();
            try
            {
                ApplyCore(robots, pickups, alpha, deltaSeconds, toScene);
            }
            finally
            {
                PresentationMarkers.WorldViews.End();
            }
        }

        private void ApplyCore(
            IReadOnlyList<RobotDisplay> robots,
            IReadOnlyList<PickupEvent> pickups,
            float alpha,
            float deltaSeconds,
            Func<System.Numerics.Vector3, System.Numerics.Vector3> toScene)
        {
            _seen.Clear();
            // Boucles indexées : un foreach sur IReadOnlyList alloue son énumérateur à chaque image.
            for (int i = 0; i < robots.Count; i++)
            {
                RobotDisplay display = robots[i];
                if (!_robots.TryGetValue(display.Id, out RobotView view))
                {
                    view = RobotView.Create(display, transform);
                    _robots.Add(display.Id, view);
                }

                view.Apply(display, alpha, deltaSeconds, toScene, Feedback);
                _seen.Add(display.Id);
            }

            Sweep(_robots, view => Destroy(view.gameObject));
            if (_robots.Count == 0)
            {
                RobotMeshes.ReleaseStale();
            }

            _seen.Clear();
            for (int i = 0; i < pickups.Count; i++)
            {
                PickupEvent pickup = pickups[i];
                if (!_pickups.TryGetValue(pickup.PickupId, out Transform shape))
                {
                    shape = PickupShape(pickup.Type);
                    _pickups.Add(pickup.PickupId, shape);
                }

                shape.position = SceneShapes.ToUnity(toScene(pickup.Position)) + (Vector3.up * 0.15f);
                shape.Rotate(0f, 90f * deltaSeconds, 0f);
                _seen.Add(pickup.PickupId);
            }

            Sweep(_pickups, shape => Destroy(shape.gameObject));
        }

        /// <summary>Objet au sol : primitive simple, couleur par type.</summary>
        private Transform PickupShape(PickupType type)
        {
            var root = new GameObject("Pickup " + type).transform;
            root.SetParent(transform, false);
            Color color = type == PickupType.Medkit ? new Color(0.9f, 0.95f, 1f)
                : type == PickupType.AmmoCrate ? SceneShapes.Accent
                : new Color(0.35f, 0.6f, 1f);
            SceneShapes.Shape(PrimitiveType.Cube, root, Vector3.zero, new Vector3(0.3f, 0.2f, 0.2f), SceneShapes.Glow(color));
            return root;
        }

        private void Sweep<T>(Dictionary<uint, T> views, Action<T> destroy)
        {
            _gone.Clear();
            foreach (KeyValuePair<uint, T> pair in views)
            {
                if (!_seen.Contains(pair.Key))
                {
                    _gone.Add(pair.Key);
                }
            }

            foreach (uint id in _gone)
            {
                destroy(views[id]);
                views.Remove(id);
            }
        }
    }
}
