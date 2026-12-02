using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Presentation;
using NUnit.Framework;
using static Game.App.Tests.SquadSessionTests;

namespace Game.App.Tests
{
    /// <summary>HUD d'escouade lu sur la session (vie, à terre et décompte, relève, série, coéquipiers
    /// nommés par <c>SquadRoster</c>, ADR 0015) et repère qui change de source sans perdre un repère juste.</summary>
    public sealed class SquadHudSourceTests
    {
        [Test]
        public void The_squad_hud_reads_health_downed_time_revive_score_and_named_teammates()
        {
            var rig = new Rig(new YawFrame(0.52f, new Vector3(2f, 0, -1f)));
            var hud = new SquadHudSource(SessionRig.Balance, rig.Session);
            rig.Remote.Teammates[1] = new Vector3(0, 1.6f, -3f);
            rig.Arrive(new SquadRosterMessage
            {
                HostSeat = 1,
                Seats = new[] { new SeatAssignmentData { Seat = 1, UserId = "u1", Connected = true, DisplayName = "Robin" }, new SeatAssignmentData { Seat = 2, UserId = "u2", Connected = true } },
            });
            rig.Arrive(new ServerFrameMessage
            {
                Scores = new[] { new ScoreUpdateMessage { Seat = 2, Health = 40, StreakScore = 320, Multiplier = 1.3f } },
                Downed = new[] { new DownedStateMessage { Seat = 2, RemainingMs = 45000, ReviveProgress = 0.25f }, new DownedStateMessage { Seat = 1, RemainingMs = 1000, ReviveProgress = 0.5f } },
            });
            rig.Step(Standing());
            Assert.AreEqual((40, 100), (hud.Health, hud.MaxHealth));
            Assert.AreEqual((320L, 1.3f), (hud.StreakScore, hud.Multiplier));
            Assert.AreEqual(PlayerStatus.Downed, hud.Status);
            Assert.AreEqual(45f, hud.DownedSecondsRemaining, 0.05f);
            Assert.AreEqual(0.25f, hud.ReviveProgress);
            for (int i = 0; i < 30; i++)
            {
                rig.Step(Standing());
            }

            Assert.AreEqual(44f, hud.DownedSecondsRemaining, 0.05f, "décompté localement entre deux DownedState");
            Assert.AreEqual(WeaponId.Pistol, hud.Weapon);
            Assert.IsNull(hud.Reserve, "pistolet : réserve illimitée");

            SquadMate mate = hud.Mates.Single();
            Assert.AreEqual(("Robin", PlayerStatus.Downed, 0.5f), (mate.DisplayName, mate.Status, mate.ReviveProgress));
            Assert.Less(Vector3.Distance(rig.Frame.SquadToLocal(new Vector3(0, 1.6f, -3f)), mate.Position), 1e-4f);
        }

        [Test]
        public void A_frame_switch_keeps_a_right_frame_until_the_new_one_is_aligned()
        {
            var aligning = new YawFrame(0.5f, new Vector3(1f, 0, 0)) { State = ColocalizationState.Aligning };
            var frames = new SquadFrameSwitch(YawFrame.Identity);
            frames.SwitchTo(aligning);
            Assert.AreEqual(ColocalizationState.Aligned, frames.State, "l'identité de l'hôte d'origine reste juste");
            Assert.AreEqual(new Vector3(1, 2, 3), frames.LocalToSquad(new Vector3(1, 2, 3)));

            aligning.State = ColocalizationState.Aligned;
            Assert.AreSame(aligning, frames.Current);
            aligning.State = ColocalizationState.Aligning;
            Assert.AreSame(aligning, frames.Current, "une resynchronisation ne revient pas à l'ancienne source");
            Assert.AreEqual(ColocalizationState.Aligning, frames.State);

            var guest = new SquadFrameSwitch(new YawFrame(0f, Vector3.Zero) { State = ColocalizationState.Aligning });
            Assert.AreEqual(ColocalizationState.Aligning, guest.State, "un invité jamais aligné n'a pas de repère");
        }
    }
}
