using System;
using Game.AR.Coloc;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.AR
{
    /// <summary>
    /// Côté hôte : affiche le QR code en plein écran, sur fond blanc, à une taille physique
    /// connue (section 5, étape 2). Un nombre entier de pixels par module garde des modules
    /// nets ; la taille en mètres vient de la densité de l'écran, corrigée par la table des
    /// modèles. Sans densité crédible, rien n'est affiché (<see cref="TryShow"/> rend faux).
    /// Le code est centré : le décalage du centre de l'écran au centre du code est nul.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Ses propres réglages de panneau UI Toolkit, en
    /// pixels constants à l'échelle 1, pour qu'une unité du panneau soit un pixel de l'écran
    /// (supposé, à constater sur appareil : le côté mesuré à la règle doit valoir
    /// <see cref="WidthMetres"/>). Les textes (« ne bougez pas ») sont à la présentation.</para>
    /// </summary>
    public sealed class HostQrDisplay : IDisposable
    {
        /// <summary>Part du petit côté de l'écran occupée par le code et sa zone blanche.</summary>
        public const float ScreenFill = 0.9f;

        readonly GameObject _root;
        readonly UIDocument _document;
        readonly PanelSettings _panel;
        Texture2D _texture;

        public HostQrDisplay()
        {
            _panel = ScriptableObject.CreateInstance<PanelSettings>();
            _panel.scaleMode = PanelScaleMode.ConstantPixelSize;
            _panel.scale = 1f;
            _panel.sortingOrder = 1000f;
            _root = new GameObject("Unbot QR");
            _document = _root.AddComponent<UIDocument>();
            _document.panelSettings = _panel;
            _root.SetActive(false);
        }

        /// <summary>Côté du code affiché, zone blanche comprise, en mètres.</summary>
        public float WidthMetres { get; private set; }

        /// <summary>Affiche le code. Faux si la densité est inconnue ou aberrante, ou l'écran
        /// trop petit pour un pixel par module.</summary>
        /// <param name="code">Code à afficher.</param>
        /// <param name="dpi">Densité corrigée par <see cref="DeviceOffsetTable.Dpi"/>.</param>
        public bool TryShow(QrCode code, float dpi)
        {
            int modules = QrTexture.Modules(code);
            int perModule = QrPhysicalSize.PixelsPerModule(Math.Min(Screen.width, Screen.height), modules, ScreenFill);
            if (perModule < 1 || !QrPhysicalSize.TryMetres(modules * perModule, dpi, out float metres))
            {
                Hide();
                return false;
            }

            if (_texture != null)
            {
                UnityEngine.Object.Destroy(_texture);
            }

            _texture = QrTexture.Create(code, perModule, TextureFormat.RGBA32);
            WidthMetres = metres;
            _root.SetActive(true);
            VisualElement root = _document.rootVisualElement;
            root.Clear();
            root.style.flexGrow = 1f;
            root.style.backgroundColor = Color.white;
            root.style.justifyContent = Justify.Center;
            root.style.alignItems = Align.Center;
            var image = new Image { image = _texture, scaleMode = ScaleMode.StretchToFill };
            image.style.width = modules * perModule;
            image.style.height = modules * perModule;
            root.Add(image);
            return true;
        }

        public void Hide()
        {
            _root.SetActive(false);
        }

        public void Dispose()
        {
            if (_texture != null)
            {
                UnityEngine.Object.Destroy(_texture);
            }

            UnityEngine.Object.Destroy(_root);
            UnityEngine.Object.Destroy(_panel);
        }
    }
}
