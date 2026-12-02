using System;
using Game.AR.Occupancy;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using CorePose = Game.Core.Contracts.Pose;

namespace Game.AR
{
    /// <summary>
    /// Lit l'image de profondeur d'environnement d'AR Foundation et la réduit à la grille
    /// d'échantillons de la grille d'occupation, sous la forme neutre <see cref="DepthFrame"/>.
    /// Ne lit que la profondeur et sa confiance : jamais l'image couleur. Rien n'est gardé
    /// au-delà des deux tableaux réutilisés d'une image à l'autre, rien n'est écrit ni transmis.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. API relue dans les sources d'AR Foundation, ARKit
    /// et ARCore 6.3.5. Restent à constater sur appareil : l'orientation de l'image par rapport
    /// à l'écran, l'ordre des lignes, la correspondance entre les paramètres intrinsèques de la
    /// caméra et l'image de profondeur, et les valeurs de <see cref="DepthSourceSettings"/>.</para>
    /// </summary>
    public sealed class DepthFrameSource
    {
        readonly AROcclusionManager _occlusion;
        readonly ARCameraManager _cameraManager;
        readonly DepthSourceSettings _source;
        readonly DepthFrameGate _gate;
        readonly int _columns;
        readonly int _rows;
        readonly float[] _depth;
        readonly byte[] _confidence;

        /// <param name="occlusion">Gestionnaire d'occlusion de la caméra AR.</param>
        /// <param name="cameraManager">Gestionnaire de la caméra AR, sur le même objet.</param>
        /// <param name="settings">Réglages de la grille, validés ici : ils donnent la taille de
        /// la grille d'échantillons.</param>
        /// <param name="source">Unités, confiance et orientation, validées ici ; <c>null</c> pour
        /// les valeurs par défaut.</param>
        public DepthFrameSource(
            AROcclusionManager occlusion,
            ARCameraManager cameraManager,
            OccupancySettings settings,
            DepthSourceSettings source = null)
        {
            settings = settings.ValidatedCopy();
            _source = (source ?? new DepthSourceSettings()).ValidatedCopy();
            _occlusion = occlusion;
            _cameraManager = cameraManager;
            _gate = new DepthFrameGate(settings.DepthFrameStep);
            _columns = settings.SampleColumns;
            _rows = settings.SampleRows;
            _depth = new float[_columns * _rows];
            _confidence = new byte[_columns * _rows];
        }

        /// <summary>
        /// Lit la dernière image de profondeur brute, si elle est nouvelle et que c'est son tour
        /// (<see cref="OccupancySettings.DepthFrameStep"/> : une sur deux en repli). L'image rendue
        /// partage ses tableaux avec cette source : elle n'est valable que jusqu'au prochain
        /// appel. Faux si cette image a déjà été lue (même <c>XRCpuImage.timestamp</c>), si la
        /// profondeur ou les paramètres de la caméra ne sont pas disponibles, ou si le format
        /// est inconnu.
        /// </summary>
        public bool TryRead(out DepthFrame frame)
        {
            frame = default;
            if (!_cameraManager.TryGetIntrinsics(out XRCameraIntrinsics intrinsics)
                || intrinsics.resolution.x <= 0 || intrinsics.resolution.y <= 0
                || !_occlusion.TryAcquireRawEnvironmentDepthCpuImage(out XRCpuImage depthImage))
            {
                return false;
            }

            // ARKit : flottants, confiance sur trois niveaux. ARCore : entiers, confiance de 0 à
            // 255 donnée pour la profondeur brute (d'où le choix de celle-ci). Unités et seuils
            // sont dans DepthSourceSettings.
            bool float32;
            double timestamp;
            try
            {
                timestamp = depthImage.timestamp;
                float32 = depthImage.format == XRCpuImage.Format.DepthFloat32;
                if (!_gate.IsNew(timestamp)
                    || !_gate.TakeTurn(timestamp)
                    || (!float32 && depthImage.format != XRCpuImage.Format.DepthUint16)
                    || !CopyDepth(depthImage, float32))
                {
                    return false;
                }
            }
            finally
            {
                depthImage.Dispose();
            }

            bool hasConfidence = false;
            if (_occlusion.TryAcquireEnvironmentDepthConfidenceCpuImage(out XRCpuImage confidenceImage))
            {
                try
                {
                    hasConfidence = confidenceImage.format == XRCpuImage.Format.OneComponent8
                        && CopyConfidence(confidenceImage, float32);
                }
                finally
                {
                    confidenceImage.Dispose();
                }
            }

            // Les paramètres intrinsèques sont ceux de l'image de la caméra ; on les ramène à la
            // grille d'échantillons en supposant que l'image de profondeur couvre le même champ.
            _gate.Accept(timestamp);
            float scaleX = (float)_columns / intrinsics.resolution.x;
            float scaleY = (float)_rows / intrinsics.resolution.y;
            Transform camera = _cameraManager.transform;
            Vector3 p = camera.position;
            Quaternion q = camera.rotation;
            var cameraPose = new CorePose(new System.Numerics.Vector3(p.x, p.y, p.z), new System.Numerics.Quaternion(q.x, q.y, q.z, q.w));
            frame = new DepthFrame(
                _depth,
                hasConfidence ? _confidence : null,
                _columns,
                _rows,
                intrinsics.focalLength.x * scaleX,
                intrinsics.focalLength.y * scaleY,
                intrinsics.principalPoint.x * scaleX,
                intrinsics.principalPoint.y * scaleY,
                DepthFrame.ImagePoseFromCamera(cameraPose, ClockwiseQuarterTurns(Screen.orientation)));
            return true;
        }

        /// <summary>Quarts de tour horaires qui redressent l'image du capteur à l'écran, à partir
        /// de la valeur réglée pour le portrait.</summary>
        int ClockwiseQuarterTurns(ScreenOrientation orientation)
        {
            int portrait = _source.PortraitClockwiseQuarterTurns;
            switch (orientation)
            {
                case ScreenOrientation.LandscapeLeft:
                    return (portrait + 3) % 4;
                case ScreenOrientation.PortraitUpsideDown:
                    return (portrait + 2) % 4;
                case ScreenOrientation.LandscapeRight:
                    return (portrait + 1) % 4;
                default:
                    return portrait;
            }
        }

        bool CopyDepth(XRCpuImage image, bool float32)
        {
            XRCpuImage.Plane plane = image.GetPlane(0);
            NativeArray<byte> data = plane.data;
            int size = float32 ? 4 : 2;
            int stride = Math.Max(plane.pixelStride, size);
            for (int j = 0; j < _rows; j++)
            {
                int row = (int)((j + 0.5f) * image.height / _rows) * plane.rowStride;
                for (int i = 0; i < _columns; i++)
                {
                    int at = row + ((int)((i + 0.5f) * image.width / _columns) * stride);
                    if (at + size > data.Length)
                    {
                        return false;
                    }

                    // Octets en petit-boutiste, comme les deux plateformes visées.
                    int low = data[at] | (data[at + 1] << 8);
                    _depth[(j * _columns) + i] = float32
                        ? BitConverter.Int32BitsToSingle(low | (data[at + 2] << 16) | (data[at + 3] << 24)) * _source.Float32DepthUnit
                        : low * _source.Uint16DepthUnit;
                }
            }

            return true;
        }

        bool CopyConfidence(XRCpuImage image, bool float32Depth)
        {
            XRCpuImage.Plane plane = image.GetPlane(0);
            NativeArray<byte> data = plane.data;
            int stride = Math.Max(plane.pixelStride, 1);
            for (int j = 0; j < _rows; j++)
            {
                int row = (int)((j + 0.5f) * image.height / _rows) * plane.rowStride;
                for (int i = 0; i < _columns; i++)
                {
                    int at = row + ((int)((i + 0.5f) * image.width / _columns) * stride);
                    if (at >= data.Length)
                    {
                        return false;
                    }

                    _confidence[(j * _columns) + i] = (byte)_source.Classify(data[at], float32Depth);
                }
            }

            return true;
        }
    }
}
