using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.TierD
{
    /// <summary>
    /// <see cref="IPlayerPose"/> du niveau D (ADR 0016, point 4) : position fixe à
    /// <see cref="TierDSettings.EyeHeightMeters"/> au-dessus de l'origine, orientation du capteur
    /// fusionné, vitesse nulle. <see cref="IsTracking"/> tombe si le capteur se tait plus de
    /// <see cref="TierDSettings.SensorTimeoutSeconds"/> (point 10, pause « suivi perdu »).
    /// <see cref="IsLightSufficient"/> est posé par le rig depuis la luminance de la caméra
    /// (pause « caméra masquée »). Sans Unity.
    /// </summary>
    public sealed class OrientationPose : IPlayerPose
    {
        readonly float _timeout;
        Quaternion _device = Quaternion.Identity;
        Quaternion _yaw = Quaternion.Identity;
        double _lastSample = double.NaN;

        public OrientationPose(TierDSettings settings)
        {
            TierDSettings valid = settings.ValidatedCopy();
            _timeout = valid.SensorTimeoutSeconds;
            Position = new Vector3(0f, valid.EyeHeightMeters, 0f);
        }

        /// <inheritdoc />
        public bool IsTracking { get; private set; }

        /// <inheritdoc />
        /// <remarks>Vrai tant que le rig ne dit pas le contraire.</remarks>
        public bool IsLightSufficient { get; set; } = true;

        /// <inheritdoc />
        public Vector3 Position { get; }

        /// <inheritdoc />
        public Quaternion Rotation => Quaternion.Normalize(_yaw * _device);

        /// <inheritdoc />
        /// <remarks>Toujours nulle : la pause de vitesse est remplacée par la pause de mouvement.</remarks>
        public Vector3 Velocity => Vector3.Zero;

        /// <summary>Vrai dès qu'un échantillon a été reçu.</summary>
        public bool HasSample => !double.IsNaN(_lastSample);

        /// <summary>Un échantillon du capteur ; ignoré s'il n'est pas plus récent que le précédent
        /// ou pas utilisable.</summary>
        /// <param name="sampleTime">Date de l'échantillon, en secondes (même horloge que <see cref="Tick"/>).</param>
        /// <param name="sensor">Quaternion du capteur, repère Android (<see cref="DeviceAttitude"/>).</param>
        public void AddSample(double sampleTime, Quaternion sensor)
        {
            if (double.IsNaN(sampleTime) || (HasSample && sampleTime <= _lastSample))
            {
                return;
            }

            Quaternion? game = DeviceAttitude.ToGame(sensor);
            if (game.HasValue)
            {
                _device = game.Value;
                _lastSample = sampleTime;
            }
        }

        /// <summary>Une image : le suivi tient si le dernier échantillon a moins de
        /// <see cref="TierDSettings.SensorTimeoutSeconds"/>.</summary>
        /// <param name="now">Temps courant, en secondes, même horloge que les échantillons.</param>
        public void Tick(double now)
        {
            IsTracking = HasSample && now - _lastSample <= _timeout;
        }

        /// <summary>« Recentrer » : le cap courant devient +Z, face au monde du jeu. L'inclinaison
        /// n'est pas touchée.</summary>
        public void Recenter()
        {
            _yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -DeviceAttitude.Heading(_device));
        }
    }
}
