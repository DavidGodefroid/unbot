using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Contracts;
using Game.Core.Testing;

namespace Game.App.Tests
{
    /// <summary>Colocalisation fixe : une rotation autour de Y puis une translation, du repère local vers
    /// celui de l'escouade (la forme de <c>SquadTransform</c> et de <c>YawTransform</c>).</summary>
    internal sealed class YawFrame : IColocalizationProvider
    {
        public YawFrame(float yaw, Vector3 translation)
        {
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            Translation = translation;
        }

        public Quaternion Rotation { get; }

        public Vector3 Translation { get; }

        /// <summary>Aligné par défaut ; un test d'invité pas encore aligné le change.</summary>
        public ColocalizationState State { get; set; } = ColocalizationState.Aligned;

        public static YawFrame Identity => new YawFrame(0, Vector3.Zero);

        public Vector3 LocalToSquad(Vector3 localPosition) => Vector3.Transform(localPosition, Rotation) + Translation;

        public Vector3 SquadToLocal(Vector3 squadPosition) => Vector3.Transform(squadPosition - Translation, Quaternion.Conjugate(Rotation));

        public Pose LocalToSquad(Pose localPose) => new Pose(LocalToSquad(localPose.Position), Quaternion.Normalize(Rotation * localPose.Rotation));

        public Pose SquadToLocal(Pose squadPose) => new Pose(SquadToLocal(squadPose.Position), Quaternion.Normalize(Quaternion.Conjugate(Rotation) * squadPose.Rotation));

        /// <summary>L'inverse : de l'escouade vers le local.</summary>
        public IColocalizationProvider Inverse() => new Inverted(this);

        private sealed class Inverted : IColocalizationProvider
        {
            private readonly YawFrame _frame;

            public Inverted(YawFrame frame) => _frame = frame;

            public ColocalizationState State => ColocalizationState.Aligned;

            public Vector3 LocalToSquad(Vector3 localPosition) => _frame.SquadToLocal(localPosition);

            public Vector3 SquadToLocal(Vector3 squadPosition) => _frame.LocalToSquad(squadPosition);

            public Pose LocalToSquad(Pose localPose) => _frame.SquadToLocal(localPose);

            public Pose SquadToLocal(Pose squadPose) => _frame.LocalToSquad(squadPose);
        }
    }

    /// <summary>Le lieu commun des tests d'escouade, repère de l'escouade : une cour de 14 × 10 m coupée
    /// par un muret de 1,1 m (comme <c>SquadArena</c> du banc de #23). Debout derrière le muret (yeux à
    /// 1,6 m), un joueur est visé ; accroupi (0,9 m), il est à couvert.</summary>
    internal static class SquadYard
    {
        public const float StandingEye = 1.6f;
        public const float CrouchedEye = 0.9f;

        public static FakeWorldGeometry Build()
        {
            var yard = new FakeWorldGeometry(-7f, -4f, 7f, 6f);
            yard.AddWalls(2.5f);
            yard.AddBox(new Vector3(-6f, 0, -2.2f), new Vector3(6f, 1.1f, -2.0f));
            yard.PlayerPosition = new Vector3(-0.5f, StandingEye, -3.2f);
            return yard;
        }
    }

    /// <summary>Faux transport : ce qui est envoyé est gardé, ce qui doit arriver est mis en file.</summary>
    internal sealed class FakeSquadMatch : ISquadMatch
    {
        private readonly Queue<IMatchMessage> _incoming = new Queue<IMatchMessage>();
        private string _pendingHost;

        public event Action<string, bool> HostChanged;

        public List<IMatchMessage> Sent { get; } = new List<IMatchMessage>();

        public Dictionary<uint, string> Seats { get; } = new Dictionary<uint, string>();

        public HashSet<uint> Disconnected { get; } = new HashSet<uint>();

        public MatchConnectionState State { get; set; } = MatchConnectionState.Connected;

        public string LocalUserId { get; set; } = "u1";

        public string HostUserId { get; private set; } = string.Empty;

        public IReadOnlyCollection<string> MemberUserIds => Seats.Values;

        public uint LocalSeat
        {
            get
            {
                foreach (KeyValuePair<uint, string> seat in Seats)
                {
                    if (seat.Value == LocalUserId)
                    {
                        return seat.Key;
                    }
                }

                return 0;
            }
        }

        public bool IsLocalHost => HostUserId.Length > 0 && HostUserId == LocalUserId;

        public int Updates { get; private set; }

        /// <summary>Nouvel hôte, annoncé au prochain <see cref="Update"/>.</summary>
        public void SetHost(string userId) => _pendingHost = userId;

        public void Arrive(IMatchMessage message) => _incoming.Enqueue(message);

        public string UserOfSeat(uint seat) => Seats.TryGetValue(seat, out string user) ? user : string.Empty;

        public bool IsSeatConnected(uint seat) => Seats.ContainsKey(seat) && !Disconnected.Contains(seat);

        public void Update()
        {
            Updates++;
            if (_pendingHost != null)
            {
                HostUserId = _pendingHost;
                _pendingHost = null;
                HostChanged?.Invoke(HostUserId, IsLocalHost);
            }
        }

        public Task JoinAsync(string matchId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task LeaveAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Send(IMatchMessage message) => Sent.Add(message);

        public bool TryReceive(out ReceivedMatchMessage received)
        {
            bool any = _incoming.Count > 0;
            received = any ? new ReceivedMatchMessage(string.Empty, _incoming.Dequeue()) : default;
            return any;
        }

        public List<T> SentOf<T>()
            where T : IMatchMessage
        {
            var found = new List<T>();
            foreach (IMatchMessage message in Sent)
            {
                if (message is T typed)
                {
                    found.Add(typed);
                }
            }

            return found;
        }
    }
}
