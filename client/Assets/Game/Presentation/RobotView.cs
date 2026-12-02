using System;
using UnityEngine;

namespace Game.Presentation
{
    /// <summary>
    /// Vue mince d'un robot : maillages générés par <see cref="RobotMeshes"/> (un objet par segment),
    /// poses de <see cref="RobotAnimator"/>, effets de <see cref="RobotEffects"/>. Tout ce qui se
    /// calcule est dans ces classes pures et testé hors Unity ; cette vue ne fait que recopier des
    /// positions, des rotations, des échelles et des intensités. Les pas mécaniques passent par le
    /// <see cref="FeedbackRouter"/> reçu (volume et réglages du joueur). ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// </summary>
    public sealed class RobotView : MonoBehaviour
    {
        private static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");
        private static readonly Color ImpactWhite = new Color(1f, 0.95f, 0.85f);
        private MaterialPropertyBlock _eyes;
        private MaterialPropertyBlock _weak;
        private RobotAnimator _animator;
        private RobotEffects _effects;
        private Transform _body;
        private Transform[] _segments;
        private MeshRenderer[] _renderers;
        private LineRenderer _laser;
        private LineRenderer _halo;
        private Transform _flash;
        private Transform _blast;
        private MeshRenderer _impact;
        private Transform[] _shards;
        private MeshRenderer[] _shardRenderers;
        private Material _metal;
        private Material _accent;
        private Material _impactWeak;
        private Material _impactBody;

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
        /// <param name="deltaSeconds">Durée de l'image.</param>
        /// <param name="toScene">Repère du jeu vers repère de la scène (une translation verticale).</param>
        /// <param name="feedback">Routage des sons, ou <c>null</c> : pas mécaniques muets.</param>
        public void Apply(RobotDisplay display, float alpha, float deltaSeconds, Func<System.Numerics.Vector3, System.Numerics.Vector3> toScene, FeedbackRouter feedback)
        {
            _animator.Update(display, alpha, deltaSeconds);
            _effects.Update(display, _animator, alpha, deltaSeconds);
            System.Numerics.Vector3 position = display.DisplayPosition(alpha);
            transform.SetPositionAndRotation(SceneShapes.ToUnity(toScene(position)), Quaternion.Euler(0f, display.DisplayYaw(alpha) * Mathf.Rad2Deg, 0f));
            _body.localScale = Vector3.one * _animator.Scale;
            // Deux lumières : les yeux suivent EyeGlow, la gemme seule flamboie à l'impact (WeakGlow).
            _eyes.SetColor(EmissionColor, SceneShapes.Accent * (2f * _animator.EyeGlow));
            _weak.SetColor(EmissionColor, SceneShapes.Accent * (2f * _animator.WeakGlow));
            for (int i = 0; i < _segments.Length; i++)
            {
                SegmentPose pose = _animator.Segments[i];
                _segments[i].localPosition = SceneShapes.ToUnity(pose.Position);
                _segments[i].localRotation = ToUnity(pose.Rotation);
                _renderers[i].SetPropertyBlock(_eyes, (int)Surface.Glow);
                _renderers[i].SetPropertyBlock(_weak, (int)Surface.Weak);
            }

            LaserEffect laser = _effects.Laser;
            _laser.enabled = _halo.enabled = laser.Visible;
            if (laser.Visible)
            {
                Vector3 start = SceneShapes.ToUnity(toScene(laser.Start));
                Vector3 end = SceneShapes.ToUnity(toScene(laser.End));
                _laser.SetPosition(0, start);
                _laser.SetPosition(1, end);
                _laser.widthMultiplier = laser.Width;
                // Halo sombre (section 7) : le jaune seul se perd sur un fond clair.
                _halo.SetPosition(0, start);
                _halo.SetPosition(1, end);
                _halo.widthMultiplier = laser.Width * HudPalette.LaserHaloWidthScale;
            }

            Place(_flash, _effects.MuzzleFlash, toScene);
            Place(_blast, _effects.Blast, toScene);
            _impact.sharedMaterial = _effects.ImpactOnWeakPoint ? _impactWeak : _impactBody;
            Place(_impact.transform, _effects.Impact, toScene);
            for (int i = 0; i < _shards.Length; i++)
            {
                bool visible = i < _effects.ShardsVisible;
                _shards[i].gameObject.SetActive(visible);
                if (visible)
                {
                    ShardEffect shard = _effects.Shards[i];
                    _shards[i].SetPositionAndRotation(SceneShapes.ToUnity(toScene(shard.Position)), ToUnity(shard.Rotation));
                    _shards[i].localScale = Vector3.one * shard.Size;
                    _shardRenderers[i].sharedMaterial = shard.Glow ? _accent : _metal;
                }
            }

            if (_animator.Landed)
            {
                feedback?.RobotLanded(display.Id, display.Type, position);
            }

            if (_animator.StepsLanded > 0)
            {
                feedback?.RobotStep(display.Id, display.Type, position);
            }
        }

        private static Quaternion ToUnity(System.Numerics.Quaternion q) => new Quaternion(q.X, q.Y, q.Z, q.W);

        /// <summary>Lueur : affichée si visible, à sa place, à sa taille ; l'intensité règle la taille.</summary>
        private static void Place(Transform glow, GlowEffect effect, Func<System.Numerics.Vector3, System.Numerics.Vector3> toScene)
        {
            glow.gameObject.SetActive(effect.Visible);
            if (effect.Visible)
            {
                glow.position = SceneShapes.ToUnity(toScene(effect.Position));
                glow.localScale = Vector3.one * (effect.Size * Mathf.Lerp(0.5f, 1f, effect.Intensity));
            }
        }

        private Transform Effect(Mesh mesh, Material material)
        {
            var effect = new GameObject("Effect");
            effect.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = effect.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            effect.transform.SetParent(transform, false);
            effect.SetActive(false);
            return effect.transform;
        }

        private void Build(RobotDisplay display)
        {
            RobotId = display.Id;
            var (model, meshes) = RobotMeshes.Of(display.Config);
            _animator = new RobotAnimator(model, display.Robots);
            _effects = new RobotEffects(model, display.Robots);
            _eyes = new MaterialPropertyBlock();
            _weak = new MaterialPropertyBlock();

            // Toutes les formes partent de la base du corps (sol, ou dessous de l'Éclaireur) ; +z devant.
            _body = new GameObject("Body").transform;
            _body.SetParent(transform, false);
            _body.localPosition = new Vector3(0f, display.BaseOffset, 0f);
            Material[] materials = { SceneShapes.Metal(SceneShapes.DarkMetal), SceneShapes.Metal(SceneShapes.DarkMetal * 1.4f), SceneShapes.Glow(SceneShapes.Accent), SceneShapes.Glow(SceneShapes.Accent) };
            _segments = new Transform[meshes.Length];
            _renderers = new MeshRenderer[meshes.Length];
            for (int i = 0; i < meshes.Length; i++)
            {
                var segment = new GameObject(model.Segments[i].Kind.ToString());
                segment.AddComponent<MeshFilter>().sharedMesh = meshes[i];
                _renderers[i] = segment.AddComponent<MeshRenderer>();
                _renderers[i].sharedMaterials = materials;
                _segments[i] = segment.transform;
                _segments[i].SetParent(_body, false);
            }

            _laser = gameObject.AddComponent<LineRenderer>();
            _laser.positionCount = 2;
            _laser.numCapVertices = 0;
            _laser.useWorldSpace = true;
            _laser.sharedMaterial = SceneShapes.Laser;
            _laser.enabled = false;
            // Une seule LineRenderer par objet : le halo a le sien.
            var halo = new GameObject("Laser Halo");
            halo.transform.SetParent(transform, false);
            _halo = halo.AddComponent<LineRenderer>();
            _halo.positionCount = 2;
            _halo.numCapVertices = 0;
            _halo.useWorldSpace = true;
            _halo.sharedMaterial = SceneShapes.LaserHalo;
            _halo.enabled = false;

            _metal = materials[0];
            _accent = materials[2];
            _impactWeak = _accent;
            _impactBody = SceneShapes.Glow(ImpactWhite);
            _flash = Effect(RobotMeshes.Gem, _accent);
            _blast = Effect(RobotMeshes.Gem, _accent);
            _impact = Effect(RobotMeshes.Gem, _impactBody).GetComponent<MeshRenderer>();
            _shards = new Transform[RobotEffects.ShardCount];
            _shardRenderers = new MeshRenderer[RobotEffects.ShardCount];
            for (int i = 0; i < _shards.Length; i++)
            {
                _shards[i] = Effect(RobotMeshes.Box, _metal);
                _shardRenderers[i] = _shards[i].GetComponent<MeshRenderer>();
            }
        }
    }
}
