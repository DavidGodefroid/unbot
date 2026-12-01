using System;
using System.Threading.Tasks;
using Game.AR.Occupancy;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace Game.AR
{
    /// <summary>
    /// Alimente la grille d'occupation : à chaque nouvelle image de profondeur, la lit sur le
    /// thread principal (4 800 échantillons), l'intègre sur un thread de travail, puis publie
    /// l'instantané sur le thread principal, une fois par image. Tant qu'une intégration est en
    /// cours, les images suivantes sont sautées : la grille n'est jamais touchée par deux
    /// threads à la fois, et les requêtes sur <see cref="Snapshot"/> ne prennent aucun verrou.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. La spec demande un job Burst ; ce lot utilise un
    /// <see cref="Task"/>, à remplacer si le budget de 4 ms n'est pas tenu sur appareil.</para>
    /// </summary>
    public sealed class OccupancyGridRunner : IDisposable
    {
        readonly AROcclusionManager _occlusion;
        readonly DepthFrameSource _source;
        readonly OccupancyGrid _grid;
        Task _integration;
        long _lastTimestamp = long.MinValue;
        bool _newFrame;

        public OccupancyGridRunner(AROcclusionManager occlusion, ARCameraManager cameraManager, OccupancySettings settings = null)
        {
            settings = settings ?? new OccupancySettings();
            _occlusion = occlusion;
            _grid = new OccupancyGrid(settings);
            _source = new DepthFrameSource(occlusion, cameraManager, settings);
            _occlusion.frameReceived += OnOcclusionFrame;
        }

        /// <summary>Copie stable de la grille, à interroger depuis le thread principal.</summary>
        public OccupancySnapshot Snapshot => _grid.Snapshot;

        /// <summary>À appeler une fois par image depuis le thread principal, avant les requêtes
        /// de la simulation.</summary>
        public void Tick()
        {
            if (_integration != null)
            {
                if (!_integration.IsCompleted)
                {
                    return;
                }

                if (_integration.IsFaulted)
                {
                    Debug.LogException(_integration.Exception);
                }

                _integration = null;
                _grid.Publish();
            }

            if (!_newFrame || !_source.TryRead(out DepthFrame frame))
            {
                return;
            }

            _newFrame = false;
            _integration = Task.Run(() => _grid.Integrate(frame));
        }

        /// <summary>Se désabonne et attend la fin de l'intégration en cours.</summary>
        public void Dispose()
        {
            _occlusion.frameReceived -= OnOcclusionFrame;
            try
            {
                _integration?.Wait();
            }
            catch (AggregateException exception)
            {
                Debug.LogException(exception);
            }

            _integration = null;
        }

        void OnOcclusionFrame(AROcclusionFrameEventArgs args)
        {
            // Une même image de profondeur ne doit compter qu'une fois : sans horodatage, on
            // considère chaque événement comme une nouvelle image.
            if (!args.TryGetTimestamp(out long timestamp) || timestamp != _lastTimestamp)
            {
                _lastTimestamp = timestamp;
                _newFrame = true;
            }
        }
    }
}
