using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Game.AR.Occupancy;
using Game.AR.Tiers;
using Game.AR.World;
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
    /// <para>Une intégration en échec est journalisée une fois par cause entre deux succès
    /// (<see cref="RetryBackoff"/>), pas à chaque image ; la grille de travail repart alors de
    /// l'instantané (<see cref="OccupancyGrid.ResetToSnapshot"/>), si bien qu'un échec au milieu
    /// de <see cref="OccupancyGrid.Commit"/> ne publie jamais de compteurs à moitié modifiés.</para>
    /// <para>Niveau C (<see cref="UsePlanes"/>) : aucune profondeur n'est lue ; à chaque changement
    /// des plans, la grille est mise à jour plan par plan (<see cref="PlaneVolumes"/> : seuls les
    /// plans nouveaux ou changés sont voxélisés, seuls leurs blocs sont publiés) dans la même
    /// tâche, sur des copies des listes faites sur le thread principal. Une tâche ne dépasse pas
    /// <see cref="PlanesOperationBudget"/>, retrait des anciens volumes compris (plus un plan ou
    /// le retrait, jamais coupés) : la suite part à l'image suivante, et la grille garde les
    /// volumes remplacés tant que tout n'est pas recalculé. La 9ᵉ tâche incomplète de suite va au
    /// bout sans budget (<see cref="PlaneVolumes.MaxIncompleteUpdates"/>). Une grille repartie de
    /// zéro n'est publiée qu'une fois complète (<see cref="PlaneVolumes.ReadyToPublish"/>).</para>
    /// <para>Niveaux A et B : <see cref="OccupancySettings.DepthFrameStep"/> à 2 n'intègre qu'une
    /// image de profondeur nouvelle sur deux (repli, désactivé par défaut ; règle dans
    /// docs/device-tests/M3.md).</para>
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. La spec demande un job Burst ; ce lot utilise un
    /// <see cref="Task"/>. Le job Burst est reporté après la mesure sur appareil (ADR 0003
    /// amendée) : il ne s'ouvre que si le repli ne suffit pas. Le délégué est créé une fois ; il
    /// reste l'objet <see cref="Task"/> alloué par intégration.</para>
    /// </summary>
    public sealed class OccupancyGridRunner : IDisposable
    {
        readonly DepthFrameSource _source;
        readonly OccupancyGrid _grid;
        readonly Action _integrate;
        readonly Action _voxelize;
        readonly PlaneVolumes _volumes;
        readonly List<VerticalPlane> _vertical = new List<VerticalPlane>();
        readonly List<HorizontalPlane> _horizontal = new List<HorizontalPlane>();
        System.Numerics.Vector3 _camera;
        bool _clearGrid;
        int _planesVersion = -1;
        readonly RetryBackoff _failures = new RetryBackoff(1f, 1f);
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
            _voxelize = VoxelizePlanes;
            _volumes = new PlaneVolumes(new PlaneVoxelizer(settings), settings) { OperationBudget = PlanesOperationBudget };
        }

        /// <summary>Budget d'une tâche du niveau C, en opérations du voxéliseur : moins de 1 ms sur
        /// le PC du banc (tools/perf : 0,9 ms par tâche de 50 000 opérations, scène extérieure). Un
        /// calcul plus gros est étalé sur les images suivantes (<see cref="PlaneVolumes.OperationBudget"/>) ;
        /// un plan n'est jamais coupé, une tâche peut donc le dépasser d'un plan. À régler au
        /// profileur sur appareil (docs/device-tests/M3.md, marqueur Unbot.AR.Planes).</summary>
        public const long PlanesOperationBudget = 50_000;

        /// <summary>Niveau C : la grille vient des plans détectés et non de la profondeur. Changer
        /// de source repart d'une grille vide.</summary>
        public bool UsePlanes { get; set; }

        /// <summary>Copie stable de la grille, à interroger depuis le thread principal.</summary>
        public OccupancySnapshot Snapshot => _grid.Snapshot;

        /// <summary>À appeler une fois par image depuis le thread principal, avant les requêtes
        /// de la simulation. Sans effet après <see cref="Dispose"/>.</summary>
        /// <param name="planes">Plans détectés, lus au niveau C seulement.</param>
        /// <param name="camera">Position de la caméra, repère de la session.</param>
        public void Tick(PlaneSource planes, System.Numerics.Vector3 camera)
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
                    // Une intégration interrompue, peut-être au milieu de Commit, laisse la grille
                    // de travail incohérente : elle repart de l'instantané, qui garde l'état de
                    // la dernière image complète. Seul le délai de RetryBackoff est inutilisé.
                    if (_failures.Failed(_integration.Exception))
                    {
                        Debug.LogException(_integration.Exception);
                    }

                    _grid.ResetToSnapshot();
                    if (_planesVersion != -1)
                    {
                        // Niveau C : les plans connus de PlaneVolumes ne sont plus ceux de la
                        // grille ; tout repart de zéro à l'image suivante.
                        _clearGrid = true;
                        _planesVersion = int.MinValue;
                    }
                }
                else
                {
                    if (_volumes.ReadyToPublish)
                    {
                        // Niveau C : une grille repartie de zéro (changement de source, tâche en
                        // échec) n'est publiée qu'une fois complète ; jusque-là l'instantané garde
                        // les volumes d'avant, au lieu de les perdre tâche après tâche.
                        ArMarkers.Publish.Begin();
                        try
                        {
                            _grid.Publish();
                        }
                        finally
                        {
                            ArMarkers.Publish.End();
                        }
                    }

                    _failures.Succeeded();
                }

                _integration = null;
            }

            if (UsePlanes != (_planesVersion != -1))
            {
                // Changement de source : rien de l'autre source ne reste dans la grille.
                _vertical.Clear();
                _horizontal.Clear();
                _planesVersion = UsePlanes ? int.MinValue : -1;
                _camera = camera;
                _clearGrid = true;
                _integration = Task.Run(_voxelize);
                return;
            }

            if (UsePlanes)
            {
                if (planes != null && planes.Version != _planesVersion)
                {
                    // Copies faites ici : PlaneSource change ses listes sur ce thread.
                    _planesVersion = planes.Version;
                    _vertical.Clear();
                    _vertical.AddRange(planes.VerticalPlanes);
                    _horizontal.Clear();
                    _horizontal.AddRange(planes.Planes);
                    _camera = camera;
                    _integration = Task.Run(_voxelize);
                }
                else if (!_volumes.Complete)
                {
                    // Budget atteint à la tâche précédente : la suite, sur les mêmes copies.
                    _integration = Task.Run(_voxelize);
                }

                return;
            }

            // _frame n'est écrit qu'ici, quand aucune intégration ne tourne, et lu par le thread
            // de travail seulement après Task.Run.
            bool read;
            ArMarkers.ReadDepth.Begin();
            try
            {
                read = _source.TryRead(out _frame);
            }
            finally
            {
                ArMarkers.ReadDepth.End();
            }

            if (read)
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
            ArMarkers.Integrate.Begin();
            try
            {
                _grid.Integrate(_frame);
            }
            finally
            {
                ArMarkers.Integrate.End();
            }
        }

        void VoxelizePlanes()
        {
            ArMarkers.Planes.Begin();
            try
            {
                VoxelizePlanesCore();
            }
            finally
            {
                ArMarkers.Planes.End();
            }
        }

        void VoxelizePlanesCore()
        {
            if (_clearGrid)
            {
                _grid.ReplaceAll(null);
                _volumes.Clear();
                _clearGrid = false;
            }

            _volumes.Update(_vertical, _horizontal, _camera, _grid, out _);
        }
    }
}
