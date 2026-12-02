using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>HUD d'escouade (annexe C) : vie et statut du serveur, armes du joueur, à terre et relève,
    /// marqueurs des coéquipiers ; la pause reste celle de la simulation de sécurité.</summary>
    public sealed class SquadHudTests
    {
        [Test]
        public void In_a_squad_the_hud_reads_the_squad_session_not_the_simulation()
        {
            var rig = Rig(out FakeSquadHud squad);
            rig.Step();
            HudModel hud = rig.Hud;
            Assert.AreEqual(HudScreen.Combat, hud.Screen, "la simulation de sécurité reste au scan ; le HUD montre le combat");
            Assert.AreEqual((70, 100, 0.7f), (hud.Health, hud.MaxHealth, hud.HealthFraction));
            Assert.IsTrue(hud.InCover);
            Assert.AreEqual(TextKey.WeaponAssaultRifle, hud.WeaponKey);
            Assert.AreEqual((25, 90, false), (hud.Magazine, hud.Reserve, hud.ReserveUnlimited));
            Assert.IsTrue(hud.IsReloading);
            Assert.AreEqual((420L, 1.4f), (hud.StreakScore, hud.Multiplier));
            Assert.IsFalse(hud.ScoreUnrecorded);
            Assert.IsFalse(hud.NoRoom);

            squad.Status = PlayerStatus.Downed;
            squad.DownedSecondsRemaining = 31.2f;
            squad.ReviveProgress = 0.6f;
            rig.Step();
            Assert.AreEqual(HudScreen.Recovery, hud.Screen);
            Assert.AreEqual(TextKey.DownedTitle, hud.RecoveryTitleKey);
            Assert.AreEqual(32, hud.RecoverySeconds);
            Assert.AreEqual(0.6f, hud.ReviveProgress);
            Assert.AreEqual("À terre : un coéquipier peut vous relever\nReprise dans 32 s\nRelève : 60 %\nScore de la série : 420", hud.RecoveryText(new TextTable(Language.French)));

            squad.Status = PlayerStatus.Recovering;
            rig.Step();
            Assert.AreEqual(HudScreen.Recovery, hud.Screen);
            Assert.AreEqual(TextKey.RecoveryTitle, hud.RecoveryTitleKey);
            Assert.AreEqual(0f, hud.ReviveProgress);

            hud.Squad = null;
            rig.Step();
            Assert.AreEqual(HudScreen.Scan, hud.Screen, "sans escouade, le HUD relit la simulation");
            Assert.AreEqual(100, hud.Health);
        }

        [Test]
        public void A_safety_pause_still_shows_the_pause_screen_with_its_reason_in_a_squad()
        {
            var rig = Rig(out FakeSquadHud squad);
            squad.Status = PlayerStatus.Downed;
            rig.Pose.IsTracking = false;
            rig.Step();
            Assert.AreEqual(HudScreen.Pause, rig.Hud.Screen, "la pause prime, même à terre");
            Assert.AreEqual(TextKey.PauseTrackingLost, rig.Hud.PauseReasonKey);
            Assert.IsFalse(rig.Hud.CanResume);
        }

        [Test]
        public void Teammates_are_marked_on_screen_or_by_an_edge_arrow_with_their_revive()
        {
            var markers = new SquadMarkers(new PresentationSettings());
            var mates = new[]
            {
                new SquadMate(2, "Robin", new Vector3(0, 1.6f, 4f), PlayerStatus.Alive, 0f),
                new SquadMate(3, string.Empty, new Vector3(0, 0.3f, -3f), PlayerStatus.Downed, 0.6f),
            };
            markers.Update(mates, new Vector3(0, 1.6f, 0), Quaternion.Identity, new ViewFrustum(60f, 0.5f));
            Assert.AreEqual(2, markers.Markers.Count);
            SquadMateMarker ahead = markers.Markers[0];
            Assert.IsTrue(ahead.OnScreen);
            Assert.AreEqual(4, ahead.DistanceMeters);
            Assert.Less(ahead.Screen.Length(), 1e-4f, "droit devant : au centre");
            SquadMateMarker behind = markers.Markers[1];
            Assert.IsFalse(behind.OnScreen, "derrière : flèche au bord");
            Assert.AreEqual(3, behind.DistanceMeters);

            var texts = new TextTable(Language.French);
            Assert.AreEqual("Robin · 4 m", ahead.Text(texts));
            Assert.AreEqual("Joueur 3 à terre · relève 60 %", behind.Text(texts));
        }

        private static SimRig Rig(out FakeSquadHud squad)
        {
            var room = new FakeWorldGeometry(-4.5f, -4.5f, 4.5f, 4.5f) { PlayerPosition = new Vector3(0.1f, 1.6f, 0.1f) };
            room.DetectedFloorArea = 0f; // simulation de sécurité : jamais de combat
            var rig = new SimRig(room, FakeBackendMode.Offline);
            squad = new FakeSquadHud();
            rig.Hud.Squad = squad;
            return rig;
        }

        private sealed class FakeSquadHud : ISquadHudSource
        {
            public int Health => 70;

            public int MaxHealth => 100;

            public bool InCover => true;

            public WeaponId Weapon => WeaponId.AssaultRifle;

            public int Magazine => 25;

            public int? Reserve => 90;

            public bool IsReloading => true;

            public float SpreadDegrees => 2f;

            public long StreakScore => 420;

            public float Multiplier => 1.4f;

            public PlayerStatus Status { get; set; }

            public float DownedSecondsRemaining { get; set; }

            public float ReviveProgress { get; set; }
        }
    }
}
