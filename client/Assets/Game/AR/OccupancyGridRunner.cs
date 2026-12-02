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
    /// Une image de profondeur déjà lue n'est pas intégrée une seconde fois
    /// (<see cref="DepthFrameGate"/>, sur l'horodatage de l'image).
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. La spec demande un job Burst ; ce lot utilise un
    /// <see cref="Task"/>, à remplacer si le budget de 4 ms n'est pas tenu sur appareil. Le
    /// délégué est créé une fois ; il reste l'objet <see cref="Task"/> alloué par intégration.</para>
    /// </summary>
    public sealed class OccupancyGridRunner : IDisposable
    {
        readonly DepthFrameSource _source;
        readonly OccupancyGrid _grid;
        readonly Action _integrate;
        DepthFrame _frame;
        Task _integration;
        bool _disposed;

        /// <param name="occlusion">Gestionnaire d'occlusion de la caméra AR.</param>
        /// <param name="cameraManager">Gestionnaire de la caméra AR.</param>
        /// <param name="settings">Réglages de la grille ; <c>null</c> pour les valeurs par défaut (annexe E, règle d'intégration de l'ADR 0004).</param>
        /// <param name="source">Réglages de lecture de la profondeur ; <c>null</c> pour les valeurs par défaut.</param>
        public OccupancyGridRunner(
            AROcclusionManager occlusion,
            ARCameraManager cameraManager,
            OccupancySettings settings = null,
            DepthSourceSettings source = null)
        {
            settings = (settings ?? new OccupancySettings()).ValidatedCopy();
            _grid = new OccupancyGrid(settings);
            _source = new DepthFrameSource(occlusion, cameraManager, settings, source);
            _integrate = IntegrateFrame;
        }

        /// <summary>Copie stable de la grille, à interroger depuis le thread principal.</summary>
        public OccupancySnapshot Snapshot => _grid.Snapshot;

        /// <summary>À appeler une fois par image depuis le thread principal, avant les requêtes
        /// de la simulation. Sans effet après <see cref="Dispose"/>.</summary>
        public void Tick()
        {
            if (_disposed)
            {
                return;
            }

            if (_integration != null)
            {
                if (!_integration.IsCompleted)
                {
                    return;
                }

                if (_integration.IsFaulted)
                {
                    // Une intégration interrompue laisse des mesures en attente : elles sont
                    // jetées, et l'instantané garde l'état de la dernière image complète.
                    Debug.LogException(_integration.Exception);
                    _grid.DiscardPending();
                }
                else
                {
                    _grid.Publish();
                }

                _integration = null;
            }

            // _frame n'est écrit qu'ici, quand aucune intégration ne tourne, et lu par le thread
            // de travail seulement après Task.Run.
            if (_source.TryRead(out _frame))
            {
                _integration = Task.Run(_integrate);
            }
        }

        /// <summary>Attend la fin de l'intégration en cours et arrête tout. Peut être appelé
        /// plusieurs fois.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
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

        void IntegrateFrame()
        {
            _grid.Integrate(_frame);
        }
    }
}
