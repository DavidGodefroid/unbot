using System;
using Game.Core.Balance;
using UnityEngine;

namespace Game.Presentation
{
    /// <summary>
    /// Un robot en formes simples (annexe C ; section 7 et <c>docs/art-direction.md</c> : jamais de
    /// forme humaine). Silhouette d'engin : deux chenilles, une coque basse plus large que haute, un
    /// caisson d'un seul bloc sans épaules ni cou, un bandeau capteur encastré dans sa face avant,
    /// un canon unique au centre de cette face, et au sommet, entre deux montants sous un toit
    /// plat, le cœur lumineux orange du point faible : un cube posé sur une arête, pas une sphère.
    /// Aucun bras, aucune jambe, aucune tête. Les volumes suivent l'emprise de <c>balance/</c>
    /// (rayon et hauteur du corps, hauteur du canon et du point faible). Lit un
    /// <see cref="RobotDisplay"/> à chaque image, rien d'autre. ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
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
            float weak = config.WeakPointHeightMeters;
            float weakRadius = config.WeakPointRadiusMeters;
            float muzzle = config.MuzzleHeightMeters;

            // Toutes les formes partent de la base du corps (sol, ou dessous de l'Éclaireur) ; +z devant.
            _body = new GameObject("Body").transform;
            _body.SetParent(transform, false);
            _body.localPosition = new Vector3(0f, display.BaseOffset, 0f);
            Material metal = SceneShapes.Metal(SceneShapes.DarkMetal);
            Material plate = SceneShapes.Metal(SceneShapes.DarkMetal * 1.4f);
            Material glow = SceneShapes.Glow(SceneShapes.Accent);
            const PrimitiveType Box = PrimitiveType.Cube;

            // Chenilles (au sol seulement) et coque : la base est la partie la plus large.
            for (int side = -1; side <= 1 && !config.Flies; side += 2)
            {
                SceneShapes.Shape(Box, _body, new Vector3(side * r * 0.72f, h * 0.07f, 0f), new Vector3(r * 0.5f, h * 0.14f, r * 2.1f), metal);
            }

            float hullTop = h * 0.26f;
            SceneShapes.Shape(Box, _body, new Vector3(0f, h * 0.2f, 0f), new Vector3(r * 1.9f, h * 0.12f, r * 1.8f), plate);

            // Caisson d'un seul bloc, jusque sous le cœur, et au-dessus du canon.
            float caseTop = Mathf.Max(Mathf.Max(h * 0.4f, muzzle + (h * 0.04f)), weak - (weakRadius * 1.6f));
            SceneShapes.Shape(Box, _body, new Vector3(0f, (hullTop + caseTop) * 0.5f, 0f), new Vector3(r * 1.7f, caseTop - hullTop, r * 1.5f), metal);

            // Bandeau capteur encastré dans la face avant.
            float sensor = Mathf.Lerp(hullTop, caseTop, 0.8f);
            SceneShapes.Shape(Box, _body, new Vector3(0f, sensor, r * 0.75f), new Vector3(r * 1.1f, h * 0.035f, 0.02f), glow);

            // Canon unique, au centre de la face avant.
            SceneShapes.Shape(Box, _body, new Vector3(0f, muzzle, r * 0.8f), new Vector3(r * 0.45f, r * 0.45f, r * 0.2f), plate);
            SceneShapes.Shape(Box, _body, new Vector3(0f, muzzle, r * 1.3f), new Vector3(0.07f, 0.07f, r), metal);

            // Montants et toit plat, de la largeur du caisson : le cœur est visible entre eux.
            float roof = h * 0.03f;
            float pillar = h - roof - caseTop;
            if (pillar > 0f)
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    SceneShapes.Shape(Box, _body, new Vector3(side * r * 0.72f, caseTop + (pillar * 0.5f), 0f), new Vector3(r * 0.25f, pillar, r * 1.2f), plate);
                }
            }

            SceneShapes.Shape(Box, _body, new Vector3(0f, h - (roof * 0.5f), 0f), new Vector3(r * 1.8f, roof, r * 1.6f), plate);

            // Cœur du point faible, posé sur une arête, à la hauteur et à la taille de la sphère touchable.
            float edge = weakRadius * 1.2f;
            SceneShapes.Shape(Box, _body, new Vector3(0f, weak, 0f), new Vector3(edge, edge, edge), glow, Quaternion.Euler(45f, 45f, 0f));

            _laser = gameObject.AddComponent<LineRenderer>();
            _laser.positionCount = 2;
            _laser.useWorldSpace = true;
            _laser.sharedMaterial = SceneShapes.Laser;
            _laser.enabled = false;
        }
    }
}
