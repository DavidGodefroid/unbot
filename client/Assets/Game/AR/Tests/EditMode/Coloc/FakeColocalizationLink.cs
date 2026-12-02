using System.Collections.Generic;
using Game.AR.Coloc;

namespace Game.AR.Tests
{
    /// <summary>Transport de test : file de réception, liste des envois.</summary>
    sealed class FakeColocalizationLink : IColocalizationLink
    {
        public readonly Queue<HostCodeSample> Inbox = new Queue<HostCodeSample>();
        public readonly List<HostCodeSample> Sent = new List<HostCodeSample>();

        public void SendHostSample(HostCodeSample sample) => Sent.Add(sample);

        public bool TryReceiveHostSample(out HostCodeSample sample)
        {
            bool any = Inbox.Count > 0;
            sample = any ? Inbox.Dequeue() : default;
            return any;
        }
    }

    /// <summary>Horloge du serveur de test : en avance de <see cref="OffsetMs"/> sur l'horloge
    /// locale, connue ou non.</summary>
    sealed class FakeServerClock : IServerClock, ISquadHost
    {
        public const string Host = "hote";

        public long OffsetMs = 1_000_000;
        public bool Known = true;

        public string HostUserId { get; set; } = Host;

        public bool TryLocalToServer(double localSeconds, out ulong serverTimeMs)
        {
            serverTimeMs = Known ? (ulong)(System.Math.Round(localSeconds * 1000.0) + OffsetMs) : 0UL;
            return Known;
        }

        public bool TryServerToLocal(ulong serverTimeMs, out double localSeconds)
        {
            localSeconds = Known ? ((long)serverTimeMs - OffsetMs) / 1000.0 : 0.0;
            return Known;
        }
    }
}
