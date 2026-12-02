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

        /// <summary>Pose non finie ou quaternion nul : l'observation est ignorée.</summary>
        RejectedInvalid = 1,
    }

    /// <summary>Verdict du dernier <see cref="AlignmentEstimator.TryCompute"/>.</summary>
    public enum WindowVerdict
    {
        Empty = 0,
        Accepted = 1,

        /// <summary>Une image s'écarte de la moyenne de plus de 3 cm ou 2° (annexe E).</summary>
        Spread = 2,

        /// <summary>Inclinaison relative moyenne de plus de 1° (ADR 0011, point 5).</summary>
        Tilt = 3,
    }

    /// <summary>
    /// Moyenne de la transformation J vers H sur plusieurs images (annexe E) : chaque image
    /// donne une paire « pose du code dans H, pose du code dans J », réduite à un lacet et une
    /// translation. Le lacet moyen est la moyenne circulaire ; la translation moyenne est
    /// recalculée avec lui. La fenêtre est rejetée, à l'appelant de recommencer :
    /// <list type="bullet">
    /// <item>si une image s'écarte de la moyenne de plus de
    /// <see cref="ColocalizationSettings.MaxPositionSpread"/> ou
    /// <see cref="ColocalizationSettings.MaxAngleSpread"/> ;</item>
    /// <item>si l'inclinaison relative moyenne, prise comme vecteur de rotation, dépasse
    /// <see cref="ColocalizationSettings.MaxTilt"/> (ADR 0011, point 5) : un bruit de suivi
    /// se moyenne vers zéro, une inclinaison constante (repères non alignés sur la gravité,
    /// axes de l'image mal supposés) reste.</item>
    /// </list>
    /// </summary>
    public sealed class AlignmentEstimator
    {
        readonly ColocalizationSettings _settings;
        readonly List<Pose> _inH = new List<Pose>();
        readonly List<Pose> _inJ = new List<Pose>();
        readonly List<float> _yaws = new List<float>();
        Vector3 _tiltSum;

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

        /// <summary>Norme de l'inclinaison relative moyenne lors du dernier calcul, en radians.</summary>
        public float LastTilt { get; private set; }

        public WindowVerdict LastVerdict { get; private set; }

        public void Clear()
        {
            _inH.Clear();
            _inJ.Clear();
            _yaws.Clear();
            _tiltSum = Vector3.Zero;
        }

        /// <summary>Ajoute une observation prise au même instant des deux côtés.</summary>
        /// <param name="codeInH">Pose du code dans le repère de l'hôte.</param>
        /// <param name="codeInJ">Pose du code dans le repère local.</param>
        public ObservationResult Add(Pose codeInH, Pose codeInJ)
        {
            if (!IsUsable(codeInH) || !IsUsable(codeInJ))
            {
                return ObservationResult.RejectedInvalid;
            }

            YawTransform single = YawTransform.FromCodePoses(codeInH, codeInJ, out Vector3 tilt);
            _inH.Add(codeInH);
            _inJ.Add(codeInJ);
            _yaws.Add(single.Yaw);
            _tiltSum += tilt;
            return ObservationResult.Accepted;
        }

        /// <summary>Vrai si la pose est finie et son quaternion d'une norme utilisable.</summary>
        public static bool IsUsable(Pose pose)
        {
            Vector3 p = pose.Position;
            Quaternion q = pose.Rotation;
            float sum = p.X + p.Y + p.Z + q.X + q.Y + q.Z + q.W;
            return !float.IsNaN(sum) && !float.IsInfinity(sum) && q.LengthSquared() > 1e-6f;
        }

        /// <summary>
        /// Moyenne des observations de la fenêtre. Faux si la fenêtre est vide ou rejetée
        /// (<see cref="LastVerdict"/>) : elle doit alors être vidée.
        /// </summary>
        public bool TryCompute(out YawTransform result)
        {
            result = YawTransform.Identity;
            LastPositionSpread = 0f;
            LastAngleSpread = 0f;
            LastTilt = 0f;
            LastVerdict = WindowVerdict.Empty;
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

            LastTilt = (_tiltSum / Count).Length();
            LastVerdict = !(LastAngleSpread <= _settings.MaxAngleSpread && LastPositionSpread <= _settings.MaxPositionSpread) ? WindowVerdict.Spread
                : !(LastTilt <= _settings.MaxTilt) ? WindowVerdict.Tilt
                : WindowVerdict.Accepted;
            return LastVerdict == WindowVerdict.Accepted;
        }
    }
}
