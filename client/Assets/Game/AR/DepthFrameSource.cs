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
    /// à l'écran, l'ordre des lignes, et la correspondance entre les paramètres intrinsèques de
    /// la caméra et l'image de profondeur.</para>
    /// </summary>
    public sealed class DepthFrameSource
    {
        // ARCore donne une confiance de 0 à 255 ; la spec ne fixe pas la coupure en trois niveaux.
        const byte ArCoreMediumConfidence = 85;
        const byte ArCoreHighConfidence = 170;

        readonly AROcclusionManager _occlusion;
        readonly ARCameraManager _cameraManager;
        readonly int _columns;
        readonly int _rows;
        readonly float[] _depth;
        readonly byte[] _confidence;

        /// <param name="occlusion">Gestionnaire d'occlusion de la caméra AR.</param>
        /// <param name="cameraManager">Gestionnaire de la caméra AR, sur le même objet.</param>
        /// <param name="settings">Réglages de la grille : donnent la taille de la grille d'échantillons.</param>
        public DepthFrameSource(AROcclusionManager occlusion, ARCameraManager cameraManager, OccupancySettings settings)
        {
            _occlusion = occlusion;
            _cameraManager = cameraManager;
            _columns = settings.SampleColumns;
            _rows = settings.SampleRows;
            _depth = new float[_columns * _rows];
            _confidence = new byte[_columns * _rows];
        }

        /// <summary>
        /// Lit la dernière image de profondeur brute. L'image rendue partage ses tableaux avec
        /// cette source : elle n'est valable que jusqu'au prochain appel. Faux si la profondeur
        /// ou les paramètres de la caméra ne sont pas disponibles, ou si le format est inconnu.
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

            // ARKit : flottants en mètres, confiance 0, 1 ou 2. ARCore : entiers en millimètres,
            // confiance de 0 à 255, donnée pour la profondeur brute (d'où le choix de celle-ci).
            bool metres;
            bool hasConfidence = false;
            try
            {
                metres = depthImage.format == XRCpuImage.Format.DepthFloat32;
                if ((!metres && depthImage.format != XRCpuImage.Format.DepthUint16) || !CopyDepth(depthImage, metres))
                {
                    return false;
                }
            }
            finally
            {
                depthImage.Dispose();
            }

            if (_occlusion.TryAcquireEnvironmentDepthConfidenceCpuImage(out XRCpuImage confidenceImage))
            {
                try
                {
                    hasConfidence = confidenceImage.format == XRCpuImage.Format.OneComponent8
                        && CopyConfidence(confidenceImage, metres);
                }
                finally
                {
                    confidenceImage.Dispose();
                }
            }

            // Les paramètres intrinsèques sont ceux de l'image de la caméra ; on les ramène à la
            // grille d'échantillons en supposant que l'image de profondeur couvre le même champ.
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

        /// <summary>Quarts de tour horaires qui redressent l'image du capteur à l'écran. Le capteur
        /// arrière est en paysage : en portrait, la droite de l'image est le bas de l'écran.
        /// Hypothèse commune à ARKit et ARCore, à constater sur appareil.</summary>
        static int ClockwiseQuarterTurns(ScreenOrientation orientation)
        {
            switch (orientation)
            {
                case ScreenOrientation.LandscapeLeft:
                    return 0;
                case ScreenOrientation.PortraitUpsideDown:
                    return 3;
                case ScreenOrientation.LandscapeRight:
                    return 2;
                default:
                    return 1;
            }
        }

        bool CopyDepth(XRCpuImage image, bool metres)
        {
            XRCpuImage.Plane plane = image.GetPlane(0);
            NativeArray<byte> data = plane.data;
            int size = metres ? 4 : 2;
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
                    _depth[(j * _columns) + i] = metres
                        ? BitConverter.Int32BitsToSingle(low | (data[at + 2] << 16) | (data[at + 3] << 24))
                        : low * 0.001f;
                }
            }

            return true;
        }

        bool CopyConfidence(XRCpuImage image, bool threeLevels)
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

                    byte value = data[at];
                    DepthConfidence level;
                    if (threeLevels)
                    {
                        level = value >= 2 ? DepthConfidence.High : (DepthConfidence)value;
                    }
                    else
                    {
                        level = value >= ArCoreHighConfidence ? DepthConfidence.High
                            : value >= ArCoreMediumConfidence ? DepthConfidence.Medium : DepthConfidence.Low;
                    }

                    _confidence[(j * _columns) + i] = (byte)level;
                }
            }

            return true;
        }
    }
}
