using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Presentation.Tests
{
    /// <summary>Un robot affiché et son animateur, nourris d'échantillons comme le fait la simulation.</summary>
    internal sealed class AnimatorRig
    {
        public const float Frame = 1f / 30f;

        private readonly RobotViewModel _view;
        private readonly uint _id;

        public AnimatorRig(RobotType type, uint id = 7, BalanceConfig balance = null)
        {
            _id = id;
            Robots = (balance ?? SimRig.Balance).Robots;
            _view = new RobotViewModel(Robots);
            Config = Robots[type];
            Model = RobotModels.Build(Config);
            Animator = new RobotAnimator(Model, Robots);
            Effects = new RobotEffects(Model, Robots);
        }

        /// <summary>Réglages communs des robots utilisés par ce banc.</summary>
        public RobotsConfig Robots { get; }

        public RobotEffects Effects { get; }

        public RobotViewModel View => _view;

        public RobotConfig Config { get; }

        public RobotModel Model { get; }

        public RobotAnimator Animator { get; }

        public RobotDisplay Display { get; private set; }

        /// <summary>Position d'un robot de ce type posé là : sol, ou centre de l'Éclaireur à 2 m.</summary>
        public Vector3 Home => Config.Flies ? new Vector3(0f, 2f, 0f) : Vector3.Zero;

        public RobotDisplay Step(RobotState state, float stateSeconds, Vector3? position = null, float aim = 0f, int? health = null, float dt = Frame, float yaw = 0f)
        {
            Position = position ?? Home;
            Yaw = yaw;
            _view.BeginCapture();
            _view.Track(new RobotSample(_id, Config, state, position ?? Home, yaw, aim, stateSeconds, health ?? Config.Health), Vector3.Zero);
            _view.EndCapture();
            Display = _view.Robots[0];
            Animator.Update(Display, 1f, dt);
            Effects.Update(Display, Animator, 1f, dt);
            return Display;
        }

        public SegmentPose Root => Animator.Segments[0];

        /// <summary>Position et lacet du dernier pas.</summary>
        public Vector3 Position { get; private set; }

        public float Yaw { get; private set; }

        /// <summary>Un point d'un segment, dans la pose courante, repère de la base du corps.</summary>
        public Vector3 Posed(int segment, Vector3 rest)
        {
            SegmentPose pose = Animator.Segments[segment];
            return pose.Position + Vector3.Transform(rest - Model.Segments[segment].Pivot, pose.Rotation);
        }

        /// <summary>Centre de la gemme du point faible affichée, repère du jeu (lacet et échelle compris).</summary>
        public Vector3 GemInWorld()
        {
            ModelPart gem = Model.Parts.Single(p => p.Role == PartRole.WeakPoint);
            Vector3 local = Posed(gem.Segment, gem.Center) * Animator.Scale;
            return Position + new Vector3(0f, Game.Core.Robots.RobotBody.BaseOffset(Config), 0f) + Vector3.Transform(local, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw));
        }

        /// <summary>Écart entre la gemme affichée et la sphère touchable de <c>Game.Core</c>, en rayons du point faible.</summary>
        public float GemDrift() => Vector3.Distance(GemInWorld(), Game.Core.Robots.RobotBody.WeakPointOf(Config, Position)) / Config.WeakPointRadiusMeters;

        public int SegmentOf(SegmentKind kind) => Model.Segments.ToList().FindIndex(s => s.Kind == kind);
    }
}
