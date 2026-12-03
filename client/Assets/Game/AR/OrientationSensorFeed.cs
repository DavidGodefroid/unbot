using System;
using Game.AR.TierD;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
#if UNITY_ANDROID || UNITY_EDITOR
using UnityEngine.InputSystem.Android;
#endif

namespace Game.AR
{
    /// <summary>
    /// Nourrit <see cref="OrientationPose"/> avec le capteur d'orientation fusionné, lu par
    /// l'Input System (ADR 0016, point 4) : Game Rotation Vector de préférence, Rotation Vector en
    /// repli, <c>AttitudeSensor.current</c> ailleurs (éditeur). Le gyroscope brut n'est pas lu.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Lu dans les sources de l'Input System 1.19.0
    /// (<c>Plugins/Android/AndroidSensors.cs</c>, <c>AndroidSupport.cs</c>, <c>Devices/Sensor.cs</c>,
    /// <c>Devices/InputDevice.cs</c>, <c>State/InputState.cs</c>, <c>Documentation~/Sensors.md</c>) :
    /// <c>AndroidGameRotationVector</c> et <c>AndroidRotationVector</c> sont des
    /// <c>AttitudeSensor</c> publics, compilés sous <c>UNITY_ANDROID || UNITY_EDITOR</c>, trouvés par
    /// <c>InputSystem.GetDevice&lt;T&gt;()</c> (exemple de la documentation, qui conseille ce
    /// repli) ; les capteurs démarrent désactivés et <c>InputSystem.EnableDevice</c> les active ;
    /// <c>attitude</c> rend le quaternion du repère Android, sans correction en portrait ;
    /// <c>lastUpdateTime</c> date le dernier événement d'état, sur l'horloge de
    /// <c>InputState.currentTime</c>. Non vérifié : la fréquence d'échantillonnage par défaut sur
    /// le Fairphone 6.</para>
    /// </summary>
    public sealed class OrientationSensorFeed : IDisposable
    {
        readonly OrientationPose _pose;
        AttitudeSensor _device;

        public OrientationSensorFeed(OrientationPose pose)
        {
            _pose = pose;
        }

        /// <summary>Nom du capteur retenu, pour le diagnostic ; <c>null</c> sans capteur.</summary>
        public string SensorName => _device?.layout;

        /// <summary>À appeler une fois par image, avant la simulation.</summary>
        public void Tick()
        {
            if (_device == null || !_device.added)
            {
                _device = Find();
                if (_device != null)
                {
                    InputSystem.EnableDevice(_device);
                }
            }

            // Avant son premier événement, le capteur rend un état nul daté de 0 : ignoré.
            if (_device != null && _device.enabled && _device.lastUpdateTime > 0.0)
            {
                UnityEngine.Quaternion q = _device.attitude.ReadValue();
                _pose.AddSample(_device.lastUpdateTime, new System.Numerics.Quaternion(q.x, q.y, q.z, q.w));
            }

            _pose.Tick(InputState.currentTime);
        }

        public void Dispose()
        {
            if (_device != null && _device.added)
            {
                InputSystem.DisableDevice(_device);
            }

            _device = null;
        }

        static AttitudeSensor Find()
        {
#if UNITY_ANDROID || UNITY_EDITOR
            AttitudeSensor sensor = InputSystem.GetDevice<AndroidGameRotationVector>();
            if (sensor != null)
            {
                return sensor;
            }

            sensor = InputSystem.GetDevice<AndroidRotationVector>();
            if (sensor != null)
            {
                return sensor;
            }
#endif
            return AttitudeSensor.current;
        }
    }
}
