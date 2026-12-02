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
            sample = default;
            while (Inbox.Count > 0)
            {
                sample = Inbox.Dequeue();
            }

            return any;
        }
    }
}
