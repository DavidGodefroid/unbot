using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>File des événements de jeu : ordre, vidage par l'appelant, borne de mémoire.</summary>
    public class GameEventLogTests
    {
        [Fact]
        public void Event_log_keeps_events_in_order_until_cleared()
        {
            var log = new GameEventLog();
            log.Add(new GameEvent(GameEventKind.ScanHint, 1));
            log.Add(new GameEvent(GameEventKind.RobotHit, 2, id: 7, amount: 20, detail: 80, flag: true, weapon: WeaponId.Pistol));

            Assert.Equal(2, log.Pending.Count);
            Assert.Equal(GameEventKind.ScanHint, log.Pending[0].Kind);
            Assert.Equal(7u, log.Pending[1].Id);
            Assert.Equal(2u, log.Pending[1].Step);
            Assert.Contains("RobotHit #7 20 80 True Pistol", log.Pending[1].ToString(), System.StringComparison.Ordinal);

            ulong hash = log.Hash;
            log.Clear();

            Assert.Empty(log.Pending);
            Assert.Equal(2, log.Emitted);
            Assert.Equal(hash, log.Hash);
        }

        [Fact]
        public void Event_log_hash_differs_when_one_field_differs()
        {
            var a = new GameEventLog();
            var b = new GameEventLog();
            a.Add(new GameEvent(GameEventKind.PlayerShot, 3, value: 1.5f, direction: Vector3.UnitZ));
            b.Add(new GameEvent(GameEventKind.PlayerShot, 3, value: 1.5f, direction: Vector3.UnitX));

            Assert.NotEqual(a.Hash, b.Hash);
        }

        [Fact]
        public void Event_log_stops_growing_at_its_capacity_and_counts_what_it_drops()
        {
            var log = new GameEventLog();
            for (int i = 0; i < GameEventLog.Capacity + 3; i++)
            {
                log.Add(new GameEvent(GameEventKind.RobotArrived, (uint)i));
            }

            Assert.Equal(GameEventLog.Capacity, log.Pending.Count);
            Assert.Equal(3, log.Dropped);
            Assert.Equal(GameEventLog.Capacity + 3, log.Emitted);
        }
    }
}
