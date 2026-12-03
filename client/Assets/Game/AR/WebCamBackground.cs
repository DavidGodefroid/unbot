using System;
using System.Runtime.InteropServices;
using Game.AR.TierD;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.AR
{
    /// <summary>
    /// Fond caméra du niveau D, hors AR Foundation (ADR 0016) : la caméra arrière par
    /// <c>WebCamTexture</c>, sur un quad enfant de la caméra du jeu, à la taille de son champ de
    /// vision et dessiné avant tout (<c>Resources/CameraBackground.shader</c>). Le champ de vision
    /// vertical de la caméra du jeu devient <c>camera_vertical_fov_deg</c>. La luminance moyenne est
    /// mesurée toutes les <see cref="LuminanceInterval"/> s sur une grille réduite, puis le tampon
    /// de pixels est effacé : aucune image n'est gardée, enregistrée ni transmise.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Signatures lues dans les sources de Unity 6000.3.29f1
    /// (<c>Modules/Audio/Public/ScriptBindings/UnityEngineWebCamTexture.bindings.cs</c> : <c>devices</c>,
    /// <c>isFrontFacing</c>, <c>kind</c>, constructeur nom, largeur, hauteur, images par seconde,
    /// <c>Play</c>, <c>Stop</c>, <c>didUpdateThisFrame</c>, <c>videoRotationAngle</c>,
    /// <c>videoVerticallyMirrored</c>, <c>GetPixels32(Color32[])</c> ;
    /// <c>Runtime/Export/Camera/Camera.bindings.cs</c> : <c>fieldOfView</c> est le champ vertical ;
    /// <c>Runtime/Export/Math/Color32.cs</c> : r, g, b, a aux octets 0 à 3). La permission caméra
    /// est demandée par <c>Game.App</c> avant. Non vérifié : la largeur rendue avant la première
    /// image (testée ici à plus de 16 pixels), le sens de rotation et de miroir.</para>
    /// </summary>
    public sealed class WebCamBackground : IDisposable
    {
        public const string ShaderResource = "CameraBackground";

        /// <summary>Bornes techniques, pas des réglages de jeu.</summary>
        public const float LuminanceInterval = 0.25f;
        public const int LuminanceGrid = 32;
        const int RequestedWidth = 1280;
        const int RequestedHeight = 720;
        const int RequestedFps = 30;

        static readonly int UvU = Shader.PropertyToID("_UvU");
        static readonly int UvV = Shader.PropertyToID("_UvV");
        readonly Camera _camera;
        readonly CameraDarkGate _dark;
        readonly WebCamTexture _texture;
        readonly GameObject _quad;
        readonly Material _material;
        Color32[] _pixels;
        double _nextLuminance;

        public WebCamBackground(Camera camera, TierDSettings settings, CameraDarkGate dark)
        {
            _camera = camera;
            _dark = dark;
            _camera.fieldOfView = settings.ValidatedCopy().CameraVerticalFovDegrees;
            string device = BackCamera();
            if (device == null)
            {
                Debug.LogError("Aucune caméra arrière : fond noir.");
                return;
            }

            _texture = new WebCamTexture(device, RequestedWidth, RequestedHeight, RequestedFps);
            Shader shader = Resources.Load<Shader>(ShaderResource);
            _material = shader != null ? new Material(shader) { name = "Camera Background", mainTexture = _texture } : null;
            _quad = new GameObject("Camera Background");
            _quad.transform.SetParent(_camera.transform, false);
            var mesh = new Mesh { name = "Camera Background" };
            mesh.vertices = new[] { new Vector3(-1f, -1f, 0f), new Vector3(1f, -1f, 0f), new Vector3(-1f, 1f, 0f), new Vector3(1f, 1f, 0f) };
            mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 };
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e4f);
            _quad.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = _quad.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            _texture.Play();
        }

        /// <summary>À appeler une fois par image.</summary>
        /// <param name="time">Temps réel, en secondes.</param>
        public void Tick(double time)
        {
            if (_texture == null || !_texture.isPlaying || _texture.width <= 16 || _material == null)
            {
                return;
            }

            // Quad au milieu du volume de vue, à la taille du champ de vision.
            float distance = (_camera.nearClipPlane + _camera.farClipPlane) * 0.5f;
            float halfHeight = distance * Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            _quad.transform.localPosition = new Vector3(0f, 0f, distance);
            _quad.transform.localScale = new Vector3(halfHeight * _camera.aspect, halfHeight, 1f);
            UvAffine uv = CameraBackgroundLayout.Compute(
                _texture.width, _texture.height, _texture.videoRotationAngle, _texture.videoVerticallyMirrored, Screen.width, Screen.height);
            _material.SetVector(UvU, new Vector4(uv.A, uv.B, uv.C, 0f));
            _material.SetVector(UvV, new Vector4(uv.D, uv.E, uv.F, 0f));

            if (!_texture.didUpdateThisFrame || time < _nextLuminance)
            {
                return;
            }

            _nextLuminance = time + LuminanceInterval;
            int count = _texture.width * _texture.height;
            if (_pixels == null || _pixels.Length != count)
            {
                _pixels = new Color32[count];
            }

            _texture.GetPixels32(_pixels);
            Span<byte> rgba = MemoryMarshal.AsBytes(_pixels.AsSpan());
            _dark.Update(time, LuminanceMeter.Average(rgba, _texture.width, _texture.height, LuminanceGrid));
            Array.Clear(_pixels, 0, _pixels.Length);
        }

        public void Dispose()
        {
            if (_texture != null)
            {
                _texture.Stop();
                UnityEngine.Object.Destroy(_texture);
            }

            if (_quad != null)
            {
                UnityEngine.Object.Destroy(_quad.GetComponent<MeshFilter>().sharedMesh);
                UnityEngine.Object.Destroy(_quad);
            }

            if (_material != null)
            {
                UnityEngine.Object.Destroy(_material);
            }

            _pixels = null;
        }

        /// <summary>Caméra arrière grand-angle de préférence, sinon la première caméra arrière.</summary>
        static string BackCamera()
        {
            string fallback = null;
            foreach (WebCamDevice device in WebCamTexture.devices)
            {
                if (device.isFrontFacing)
                {
                    continue;
                }

                if (device.kind == WebCamKind.WideAngle)
                {
                    return device.name;
                }

                fallback ??= device.name;
            }

            return fallback;
        }
    }
}
