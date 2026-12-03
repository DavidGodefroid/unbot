using System;
using Game.AR.TierD;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Game.AR
{
    /// <summary>
    /// Rig du niveau D (ADR 0016), sans AR Foundation : pose 3DoF (<see cref="OrientationPose"/>,
    /// nourrie par <see cref="OrientationSensorFeed"/>), sol plat (<see cref="FlatWorldGeometry"/>),
    /// fond caméra (<see cref="WebCamBackground"/>), caméra masquée (<see cref="CameraDarkGate"/>,
    /// reportée dans <c>IsLightSufficient</c>) et pause de mouvement
    /// (<see cref="MotionPauseDetector"/>, accéléromètre). Il oriente la caméra du jeu à chaque
    /// <see cref="Tick"/>. <c>Game.App</c> le crée à la place d'<c>ArRig</c> et branche les pauses.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Accéléromètre lu comme dans
    /// <c>AccelerometerFeed</c> (Input System 1.19.0, <c>Devices/Sensor.cs</c>), en g sur Android
    /// (<c>AndroidSensors.cs</c>), converti en m/s² ; daté par <c>lastUpdateTime</c>.</para>
    /// </summary>
    public sealed class TierDRig : IDisposable
    {
        readonly Camera _camera;
        readonly OrientationSensorFeed _orientation;
        readonly WebCamBackground _background;
        Accelerometer _accelerometer;

        /// <param name="camera">Caméra du jeu, sans parent qui bouge : le repère du monde est celui du jeu.</param>
        /// <param name="settings">Réglages de <c>balance/tier_d.json</c>.</param>
        /// <param name="navCellSize">Côté des cases de navigation, celui de <c>WorldSettings</c>.</param>
        public TierDRig(Camera camera, TierDSettings settings, float navCellSize)
        {
            _camera = camera;
            Pose = new OrientationPose(settings);
            Geometry = new FlatWorldGeometry(settings, navCellSize);
            Dark = new CameraDarkGate(settings);
            Motion = new MotionPauseDetector(settings);
            _orientation = new OrientationSensorFeed(Pose);
            _background = new WebCamBackground(camera, settings, Dark);
        }

        public OrientationPose Pose { get; }

        public FlatWorldGeometry Geometry { get; }

        public CameraDarkGate Dark { get; }

        public MotionPauseDetector Motion { get; }

        /// <summary>Faux sans accéléromètre : la pause de mouvement ne peut pas se déclencher.</summary>
        public bool HasAccelerometer => _accelerometer != null;

        /// <summary>« Recentrer » : le cap courant devient l'avant du monde du jeu.</summary>
        public void Recenter() => Pose.Recenter();

        /// <summary>Une image, avant la simulation.</summary>
        /// <param name="realtime">Temps réel, insensible à la pause du jeu
        /// (<c>Time.realtimeSinceStartupAsDouble</c>).</param>
        public void Tick(double realtime)
        {
            _orientation.Tick();
            _background.Tick(realtime);
            Pose.IsLightSufficient = !Dark.IsDark;
            TickAccelerometer();

            System.Numerics.Quaternion q = Pose.Rotation;
            System.Numerics.Vector3 p = Pose.Position;
            _camera.transform.SetPositionAndRotation(new Vector3(p.X, p.Y, p.Z), new Quaternion(q.X, q.Y, q.Z, q.W));
        }

        public void Dispose()
        {
            _orientation.Dispose();
            _background.Dispose();
            if (_accelerometer != null && _accelerometer.added)
            {
                InputSystem.DisableDevice(_accelerometer);
            }

            _accelerometer = null;
        }

        void TickAccelerometer()
        {
            if (_accelerometer == null && Accelerometer.current != null)
            {
                _accelerometer = Accelerometer.current;
                InputSystem.EnableDevice(_accelerometer);
            }

            if (_accelerometer == null || !_accelerometer.enabled)
            {
                Motion.Reset();
                return;
            }

            if (_accelerometer.lastUpdateTime <= 0.0)
            {
                return; // état nul avant le premier événement : il fausserait l'écart-type
            }

            Vector3 g = _accelerometer.acceleration.ReadValue();
            var mps2 = new System.Numerics.Vector3(g.x, g.y, g.z) * MotionPauseDetector.StandardGravity;
            Motion.Add(_accelerometer.lastUpdateTime, mps2);
        }
    }
}
