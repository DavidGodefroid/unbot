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

        private readonly RobotViewModel _view = new RobotViewModel(SimRig.Balance.Robots);
        private readonly uint _id;

        public AnimatorRig(RobotType type, uint id = 7)
        {
            _id = id;
            Config = SimRig.Balance.Robots[type];
            Model = RobotModels.Build(Config);
            Animator = new RobotAnimator(Model, SimRig.Balance.Robots);
            Effects = new RobotEffects(Model, SimRig.Balance.Robots);
        }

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
            _view.BeginCapture();
            _view.Track(new RobotSample(_id, Config, state, position ?? Home, yaw, aim, stateSeconds, health ?? Config.Health), Vector3.Zero);
            _view.EndCapture();
            Display = _view.Robots[0];
            Animator.Update(Display, 1f, dt);
            Effects.Update(Display, Animator, 1f, dt);
            return Display;
        }

        public SegmentPose Root => Animator.Segments[0];

        public int SegmentOf(SegmentKind kind) => Model.Segments.ToList().FindIndex(s => s.Kind == kind);
    }
}
