using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.Coloc
{
    /// <summary>Sort d'une observation donnée à <see cref="AlignmentEstimator.Add"/>.</summary>
    public enum ObservationResult
    {
        Accepted = 0,

        /// <summary>Inclinaison relative trop forte : mesure aberrante, ou repères non
        /// alignés sur la gravité. L'observation est ignorée.</summary>
        RejectedTilt = 1,
    }

    /// <summary>
    /// Moyenne de la transformation J vers H sur plusieurs images (annexe E) : chaque image
    /// donne une paire « pose du code dans H, pose du code dans J », réduite à un lacet et une
    /// translation. Le lacet moyen est la moyenne circulaire ; la translation moyenne est
    /// recalculée avec lui. Si une image s'écarte de la moyenne de plus de
    /// <see cref="ColocalizationSettings.MaxPositionSpread"/> ou
    /// <see cref="ColocalizationSettings.MaxAngleSpread"/>, la fenêtre est rejetée : à
    /// l'appelant de recommencer.
    /// </summary>
    public sealed class AlignmentEstimator
    {
        readonly ColocalizationSettings _settings;
        readonly List<Pose> _inH = new List<Pose>();
        readonly List<Pose> _inJ = new List<Pose>();
        readonly List<float> _yaws = new List<float>();

        /// <param name="settings">Réglages ; <c>null</c> pour les valeurs par défaut.</param>
        public AlignmentEstimator(ColocalizationSettings settings = null)
        {
            _settings = (settings ?? new ColocalizationSettings()).ValidatedCopy();
        }

        /// <summary>Nombre d'observations retenues dans la fenêtre courante.</summary>
        public int Count => _yaws.Count;

        /// <summary>Vrai quand la fenêtre a assez d'observations pour conclure.</summary>
        public bool IsFull => Count >= _settings.RequiredSamples;

        /// <summary>Plus grand écart de position à la moyenne lors du dernier calcul, en mètres.</summary>
        public float LastPositionSpread { get; private set; }

        /// <summary>Plus grand écart de lacet à la moyenne lors du dernier calcul, en radians.</summary>
        public float LastAngleSpread { get; private set; }

        public void Clear()
        {
            _inH.Clear();
            _inJ.Clear();
            _yaws.Clear();
        }

        /// <summary>Ajoute une observation prise au même instant des deux côtés.</summary>
        /// <param name="codeInH">Pose du code dans le repère de l'hôte.</param>
        /// <param name="codeInJ">Pose du code dans le repère local.</param>
        public ObservationResult Add(Pose codeInH, Pose codeInJ)
        {
            YawTransform single = YawTransform.FromCodePoses(codeInH, codeInJ, out float tilt);
            if (!(tilt <= _settings.MaxTilt))
            {
                return ObservationResult.RejectedTilt;
            }

            _inH.Add(codeInH);
            _inJ.Add(codeInJ);
            _yaws.Add(single.Yaw);
            return ObservationResult.Accepted;
        }

        /// <summary>
        /// Moyenne des observations de la fenêtre. Faux si la fenêtre est vide ou si une
        /// observation s'écarte trop de la moyenne : la fenêtre doit alors être vidée.
        /// </summary>
        public bool TryCompute(out YawTransform result)
        {
            result = YawTransform.Identity;
            LastPositionSpread = 0f;
            LastAngleSpread = 0f;
            if (Count == 0)
            {
                return false;
            }

            double sin = 0, cos = 0;
            foreach (float yaw in _yaws)
            {
                sin += Math.Sin(yaw);
                cos += Math.Cos(yaw);
            }

            float meanYaw = (float)Math.Atan2(sin, cos);
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, meanYaw);
            Vector3 sum = Vector3.Zero;
            for (int i = 0; i < Count; i++)
            {
                sum += _inH[i].Position - Vector3.Transform(_inJ[i].Position, rotation);
            }

            result = new YawTransform(meanYaw, sum / Count);
            for (int i = 0; i < Count; i++)
            {
                LastAngleSpread = MathF.Max(LastAngleSpread, MathF.Abs(YawTransform.WrapAngle(_yaws[i] - meanYaw)));
                LastPositionSpread = MathF.Max(LastPositionSpread, Vector3.Distance(result.Apply(_inJ[i].Position), _inH[i].Position));
            }

            return LastAngleSpread <= _settings.MaxAngleSpread && LastPositionSpread <= _settings.MaxPositionSpread;
        }
    }
}
