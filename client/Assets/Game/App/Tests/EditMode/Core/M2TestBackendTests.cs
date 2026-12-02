using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Presentation;
using NUnit.Framework;

namespace Game.App.Tests
{
    /// <summary>Le build de test de M2 donne un Soldat, et rien d'autre, à chaque groupe.</summary>
    public sealed class M2TestBackendTests
    {
        [Test]
        public void Every_encounter_is_one_soldier_without_pickups_and_its_summary_scores_nothing()
        {
            var backend = new M2TestBackend(2, 42UL);
            Assert.IsTrue(backend.IsOnline);
            var request = new EncounterRequest { PlayableAreaM2 = 200f, DeviceTier = DeviceTier.A };
            Encounter first = backend.RequestEncounterAsync(request, default).Result.Value;
            Encounter second = backend.RequestEncounterAsync(request, default).Result.Value;
            foreach (Encounter encounter in new[] { first, second })
            {
                Assert.AreEqual(1, encounter.Robots.Count);
                Assert.AreEqual(RobotType.Soldier, encounter.Robots[0].Type);
                Assert.AreEqual(0, encounter.Pickups.Count);
                Assert.AreEqual(2, encounter.ThreatLevel);
            }

            Assert.AreNotEqual(first.EncounterId, second.EncounterId);
            Assert.AreNotEqual(first.Seed, second.Seed);
            Assert.AreEqual((1, 2), (first.Wave, second.Wave));
            Assert.AreEqual(BackendErrorCode.Offline, backend.CompleteEncounterAsync(new EncounterSummary(), default).Result.Error);
            Assert.AreEqual(BackendErrorCode.Offline, backend.GetProfileAsync(default).Result.Error);
        }

        [Test]
        public void In_the_living_room_each_group_is_a_single_soldier()
        {
            var backend = new M2TestBackend(SessionRig.Balance.Spawn.ThreatDefaultWithoutLocation, 9UL);
            var rig = new SessionRig(FakeWorldGeometry.LivingRoom(), backend: backend);
            rig.Geometry.DetectedFloorArea = 20f;
            int groups = 0;
            Robot soldier = null;
            rig.BeforeFrame = () =>
            {
                Assert.LessOrEqual(rig.Sim.Robots.Count, 1, "jamais plus d'un robot");
                if (soldier == null || soldier.State == RobotState.Destroyed)
                {
                    return;
                }

                // Le joueur vise le point faible depuis une case d'où il le voit.
                Vector3 weak = RobotBody.WeakPointOf(soldier.Config, soldier.Position);
                if (!rig.Geometry.IsLineClear(rig.Pose.Position, weak))
                {
                    rig.MoveTo(spot => rig.Geometry.IsLineClear(spot, weak), soldier.Position);
                }

                rig.Pose.LookAt(weak);
            };
            rig.Session.AddListener(new Listener(e =>
            {
                if (e.Kind == GameEventKind.GroupStarted)
                {
                    groups++;
                    Assert.AreEqual(1, rig.Sim.Robots.Count, $"groupe {groups}");
                    Assert.AreEqual(RobotType.Soldier, rig.Sim.Robots[0].Type, $"groupe {groups}");
                    Assert.AreEqual((1, 0), (rig.Sim.PlacedRobots, rig.Sim.UnplacedRobots), $"groupe {groups}");
                    Assert.IsTrue(rig.Sim.IsEncounterCredited, "rencontre de M2TestBackend, pas du générateur local");
                    soldier = rig.Sim.Robots[0];
                }
            }));

            for (int i = 0; i < 60 * 300 && groups < 3; i++)
            {
                bool press = i % 4 == 0;
                rig.Tick(new RawInput(fireDown: press, firePressedThisFrame: press));
            }

            Assert.GreaterOrEqual(groups, 3, "trois groupes de suite");
            Assert.AreEqual(groups, backend.EncounterRequests);
            Assert.AreEqual(0, rig.Count(GameEventKind.PlayingOffline), "jamais de groupe généré sur place");
        }

        private sealed class Listener : IGameEventListener
        {
            private readonly System.Action<GameEvent> _on;

            public Listener(System.Action<GameEvent> on) => _on = on;

            public void OnGameEvent(in GameEvent gameEvent) => _on(gameEvent);
        }
    }
}
