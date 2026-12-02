using System;
using Game.Core.Balance;
using UnityEngine;

namespace Game.Presentation
{
    /// <summary>
    /// Un robot en formes simples (annexe C ; section 7 : jamais de forme humaine) : châssis
    /// cylindrique bas, caisson anguleux, un seul « œil » capteur et un point faible orange
    /// lumineux, canon. Lit un <see cref="RobotDisplay"/> à chaque image, rien d'autre.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ, JAMAIS EXÉCUTÉ.
    /// </summary>
    public sealed class RobotView : MonoBehaviour
    {
        private const float DropHeight = 1.5f;
        private Transform _body;
        private LineRenderer _laser;

        public uint RobotId { get; private set; }

        public static RobotView Create(RobotDisplay display, Transform parent)
        {
            var root = new GameObject("Robot " + display.Id);
            root.transform.SetParent(parent, false);
            RobotView view = root.AddComponent<RobotView>();
            view.Build(display);
            return view;
        }

        /// <param name="display">Modèle d'affichage.</param>
        /// <param name="alpha">Avancement entre les deux derniers pas.</param>
        /// <param name="toScene">Repère du jeu vers repère de la scène.</param>
        public void Apply(RobotDisplay display, float alpha, Func<System.Numerics.Vector3, System.Numerics.Vector3> toScene)
        {
            Vector3 position = SceneShapes.ToUnity(toScene(display.DisplayPosition(alpha)));
            float scale = 1f;
            if (display.Animation == RobotAnimation.Arriving)
            {
                // Largage : descend du plafond en grandissant.
                position.y += (1f - display.Progress) * DropHeight;
                scale = Mathf.Lerp(0.3f, 1f, display.Progress);
            }
            else if (display.Animation == RobotAnimation.Destroyed)
            {
                scale = 1f - display.Progress;
            }

            transform.SetPositionAndRotation(position, Quaternion.Euler(0f, display.DisplayYaw(alpha) * Mathf.Rad2Deg, 0f));
            _body.localScale = Vector3.one * scale;

            _laser.enabled = display.LaserVisible;
            if (display.LaserVisible)
            {
                _laser.SetPosition(0, SceneShapes.ToUnity(toScene(display.LaserStart(alpha))));
                _laser.SetPosition(1, SceneShapes.ToUnity(toScene(display.LaserEnd)));
                _laser.widthMultiplier = Mathf.Lerp(0.004f, 0.012f, display.Progress);
            }
        }

        private void Build(RobotDisplay display)
        {
            RobotId = display.Id;
            RobotConfig config = display.Config;
            float r = config.BodyRadiusMeters;
            float h = config.BodyHeightMeters;

            // Toutes les formes partent de la base du corps (sol, ou dessous de l'Éclaireur).
            _body = new GameObject("Body").transform;
            _body.SetParent(transform, false);
            _body.localPosition = new Vector3(0f, display.BaseOffset, 0f);
            Color metal = SceneShapes.DarkMetal;
            SceneShapes.Primitive(PrimitiveType.Cylinder, _body, new Vector3(0f, h * 0.1f, 0f), new Vector3(r * 2f, h * 0.1f, r * 2f), metal);
            SceneShapes.Primitive(PrimitiveType.Cube, _body, new Vector3(0f, h * 0.55f, 0f), new Vector3(r * 1.6f, h * 0.7f, r * 1.3f), metal * 1.3f);
            SceneShapes.Primitive(PrimitiveType.Sphere, _body, new Vector3(0f, config.WeakPointHeightMeters, 0f), Vector3.one * config.WeakPointRadiusMeters * 2f, SceneShapes.Accent, emissive: true);
            SceneShapes.Primitive(PrimitiveType.Sphere, _body, new Vector3(0f, h * 0.75f, r * 0.66f), Vector3.one * r * 0.35f, SceneShapes.Accent, emissive: true);
            SceneShapes.Primitive(PrimitiveType.Cube, _body, new Vector3(r * 0.6f, config.MuzzleHeightMeters, r), new Vector3(0.06f, 0.06f, r * 1.2f), metal);

            _laser = gameObject.AddComponent<LineRenderer>();
            _laser.positionCount = 2;
            _laser.useWorldSpace = true;
            _laser.material = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            _laser.material.SetColor("_BaseColor", SceneShapes.Laser);
            _laser.enabled = false;
        }
    }
}
