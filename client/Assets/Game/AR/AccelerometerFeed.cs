using System;
using Game.AR.Coloc;
using UnityEngine.InputSystem;

namespace Game.AR
{
    /// <summary>
    /// Nourrit le détecteur d'immobilité de l'hôte avec l'accéléromètre (section 5, étape 3),
    /// une fois par image.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Lu dans les sources de l'Input System 1.19.0
    /// (<c>Devices/Sensor.cs</c>) : les capteurs démarrent désactivés,
    /// <c>InputSystem.EnableDevice(Accelerometer.current)</c> les active ;
    /// <c>Accelerometer.current</c> vaut <c>null</c> sans accéléromètre ; la valeur comprend la
    /// gravité. Unité non confirmée (g ou m/s²) : le détecteur ne dépend pas de l'unité.</para>
    /// </summary>
    public sealed class AccelerometerFeed : IDisposable
    {
        readonly StillnessDetector _detector;
        Accelerometer _device;

        public AccelerometerFeed(StillnessDetector detector)
        {
            _detector = detector;
        }

        /// <summary>Vrai si l'appareil a un accéléromètre. Sans lui, l'hôte n'est jamais
        /// déclaré immobile : la colocalisation ne peut pas aboutir.</summary>
        public bool IsAvailable => Accelerometer.current != null;

        /// <param name="time">Temps de l'image, en secondes, croissant.</param>
        public void Tick(double time)
        {
            if (_device == null && Accelerometer.current != null)
            {
                _device = Accelerometer.current;
                InputSystem.EnableDevice(_device);
            }

            if (_device == null || !_device.enabled)
            {
                _detector.Reset();
                return;
            }

            UnityEngine.Vector3 a = _device.acceleration.ReadValue();
            _detector.Add(time, new System.Numerics.Vector3(a.x, a.y, a.z));
        }

        public void Dispose()
        {
            if (_device != null && _device.added)
            {
                InputSystem.DisableDevice(_device);
            }

            _device = null;
        }
    }
}
