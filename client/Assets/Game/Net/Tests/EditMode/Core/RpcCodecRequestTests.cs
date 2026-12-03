using System;
using Game.Core.Contracts;
using Game.Net.Json;
using NUnit.Framework;

namespace Game.Net.Tests
{
    /// <summary>Entrées des RPC : le texte attendu est celui des exemples de docs/rpc.md, plus <c>api_version</c>.</summary>
    public sealed class RpcCodecRequestTests
    {
        private const string V = "{\"api_version\":\"1.0\"";

        [Test]
        public void SimpleInputsMatchTheContract()
        {
            Assert.AreEqual(V + "}", RpcCodec.EncodeGetProfile());
            Assert.AreEqual(V + ",\"cell\":\"891f1d48a37ffff\"}", RpcCodec.EncodeEnterCell("891f1d48a37ffff"));
            Assert.AreEqual(V + ",\"cell\":\"891f1d48a37ffff\"}", RpcCodec.EncodeCreateSquad("891f1d48a37ffff"));
            Assert.AreEqual(V + "}", RpcCodec.EncodeCreateSquad(string.Empty));
            Assert.AreEqual(V + ",\"join_token\":\"opaque\"}", RpcCodec.EncodeJoinSquad("opaque"));
            Assert.AreEqual(V + ",\"kind\":\"WEEKLY\",\"cursor\":\"\"}", RpcCodec.EncodeGetLeaderboard(LeaderboardKind.Weekly, null));
            Assert.AreEqual(V + ",\"kind\":\"BEST_STREAK\",\"cursor\":\"c\"}", RpcCodec.EncodeGetLeaderboard(LeaderboardKind.BestStreak, "c"));
        }

        [Test]
        public void EncounterRequestMatchesTheContract()
        {
            var request = new EncounterRequest { Cell = "891f1d48a37ffff", PlayableAreaM2 = 34.5f, DeviceTier = DeviceTier.A };

            Assert.AreEqual(V + ",\"cell\":\"891f1d48a37ffff\",\"playable_area_m2\":34.5,\"device_tier\":\"A\"}", RpcCodec.Encode(request));
        }

        [Test]
        public void EncounterRequestWithoutStreakEndedIsExactlyTheExampleOfTheContract()
        {
            // docs/rpc.md : entrée { "cell": ..., "playable_area_m2": 34.5, "device_tier": "A" }. Faux, le champ
            // est omis : un serveur d'avant l'ADR 0006 reçoit exactement ce qu'il recevait.
            var request = new EncounterRequest { Cell = "891f1d48a37ffff", PlayableAreaM2 = 34.5f, DeviceTier = DeviceTier.A, StreakEnded = false };

            string json = RpcCodec.Encode(request);

            Assert.AreEqual(V + ",\"cell\":\"891f1d48a37ffff\",\"playable_area_m2\":34.5,\"device_tier\":\"A\"}", json);
            StringAssert.DoesNotContain("streak_ended", json);
            Assert.IsFalse(RpcCodec.DecodeEncounterRequest(JsonValue.Parse(json)).StreakEnded);
        }

        [Test]
        public void EncounterRequestCarriesStreakEndedWhenTrue()
        {
            // ADR 0006 : mort depuis la dernière rencontre réglée, sans que le serveur l'ait apprise.
            var request = new EncounterRequest { Cell = "891f1d48a37ffff", PlayableAreaM2 = 34.5f, DeviceTier = DeviceTier.A, StreakEnded = true };

            string json = RpcCodec.Encode(request);

            Assert.AreEqual(V + ",\"cell\":\"891f1d48a37ffff\",\"playable_area_m2\":34.5,\"device_tier\":\"A\",\"streak_ended\":true}", json);
            Assert.IsTrue(RpcCodec.DecodeEncounterRequest(JsonValue.Parse(json)).StreakEnded);
        }

        [Test]
        public void EncounterRequestDecodesAnExplicitFalseStreakEnded()
        {
            string json = V + ",\"playable_area_m2\":12,\"device_tier\":\"C\",\"streak_ended\":false}";

            Assert.IsFalse(RpcCodec.DecodeEncounterRequest(JsonValue.Parse(json)).StreakEnded);
        }

        [Test]
        public void EncounterRequestOmitsTheCellWhenLocationIsDenied()
        {
            var request = new EncounterRequest { Cell = string.Empty, PlayableAreaM2 = 12f, DeviceTier = DeviceTier.C };

            string json = RpcCodec.Encode(request);

            Assert.AreEqual(V + ",\"playable_area_m2\":12,\"device_tier\":\"C\"}", json);
            Assert.AreEqual(string.Empty, RpcCodec.DecodeEncounterRequest(JsonValue.Parse(json)).Cell);
        }

        /// <summary>Parcourt toute l'énumération : une valeur ajoutée plus tard sans entrée dans
        /// <c>Tiers</c> fait échouer ce test au lieu d'être oubliée (ADR 0016).</summary>
        [Test]
        public void EveryDeviceTierRoundTripsThroughTheRpcCodec()
        {
            foreach (DeviceTier tier in (DeviceTier[])Enum.GetValues(typeof(DeviceTier)))
            {
                var request = new EncounterRequest { Cell = "891f1d48a37ffff", PlayableAreaM2 = 12f, DeviceTier = tier };

                string json = RpcCodec.Encode(request);

                StringAssert.Contains("\"device_tier\":\"" + tier + "\"", json, "nom du niveau " + tier);
                Assert.AreEqual(tier, RpcCodec.DecodeEncounterRequest(JsonValue.Parse(json)).DeviceTier, "aller-retour de " + tier);
            }
        }

        [Test]
        public void EncounterRequestRoundTrips()
        {
            var request = new EncounterRequest { Cell = "891f1d48a37ffff", PlayableAreaM2 = 0.1f, DeviceTier = DeviceTier.B };

            EncounterRequest back = RpcCodec.DecodeEncounterRequest(JsonValue.Parse(RpcCodec.Encode(request)));

            Assert.AreEqual(request.Cell, back.Cell);
            Assert.AreEqual(request.PlayableAreaM2, back.PlayableAreaM2);
            Assert.AreEqual(request.DeviceTier, back.DeviceTier);
            Assert.AreEqual(request.StreakEnded, back.StreakEnded);
        }

        [Test]
        public void SummaryMatchesTheContract()
        {
            var summary = new EncounterSummary
            {
                EncounterId = "uuid",
                DurationMs = 48200,
                ShotsFired = 61,
                Kills = new[] { new EncounterKill { RobotId = 1, Weapon = WeaponId.Pistol, WeakPoint = false, AtMs = 12040 } },
                DamageTaken = 38,
                Died = false,
            };

            Assert.AreEqual(
                V + ",\"encounter_id\":\"uuid\",\"duration_ms\":48200,\"shots_fired\":61,"
                + "\"kills\":[{\"robot_id\":1,\"weapon\":\"PISTOL\",\"weak_point\":false,\"at_ms\":12040}],"
                + "\"damage_taken\":38,\"died\":false}",
                RpcCodec.Encode(summary));
        }

        [Test]
        public void SummaryRoundTrips()
        {
            var summary = new EncounterSummary
            {
                EncounterId = "0b5e2a1c-0000-4000-8000-000000000001",
                DurationMs = int.MaxValue,
                ShotsFired = 7,
                Kills = new[]
                {
                    new EncounterKill { RobotId = uint.MaxValue, Weapon = WeaponId.SniperRifle, WeakPoint = true, AtMs = 1 },
                    new EncounterKill { RobotId = 2, Weapon = WeaponId.AssaultRifle, WeakPoint = false, AtMs = 900 },
                },
                DamageTaken = 100,
                Died = true,
            };
            string json = RpcCodec.Encode(summary);

            EncounterSummary back = RpcCodec.DecodeSummary(JsonValue.Parse(json));

            Assert.AreEqual(json, RpcCodec.Encode(back));
            Assert.AreEqual(2, back.Kills.Count);
            Assert.AreEqual(uint.MaxValue, back.Kills[0].RobotId);
            Assert.AreEqual(WeaponId.SniperRifle, back.Kills[0].Weapon);
            Assert.IsTrue(back.Kills[0].WeakPoint);
            Assert.IsTrue(back.Died);
        }

        [Test]
        public void SummaryWithoutKillsWritesAnEmptyArray()
        {
            StringAssert.Contains("\"kills\":[]", RpcCodec.Encode(new EncounterSummary { EncounterId = "x" }));
        }

        [Test]
        public void RejectsWhatJsonCannotCarry()
        {
            Assert.Throws<ArgumentException>(() => RpcCodec.Encode(new EncounterRequest { PlayableAreaM2 = float.NaN }));
            Assert.Throws<ArgumentOutOfRangeException>(() => RpcCodec.Encode(new EncounterRequest { PlayableAreaM2 = 1f, DeviceTier = (DeviceTier)9 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => RpcCodec.EncodeGetLeaderboard((LeaderboardKind)7, string.Empty));
        }

        [Test]
        public void EnumerationsUseTheNamesOfTheProto()
        {
            Assert.AreEqual("PISTOL,ASSAULT_RIFLE,SNIPER_RIFLE", string.Join(",", RpcCodec.Name(WeaponId.Pistol), RpcCodec.Name(WeaponId.AssaultRifle), RpcCodec.Name(WeaponId.SniperRifle)));
            Assert.AreEqual("SCOUT,SOLDIER,BRUTE,MARKSMAN", string.Join(",", RpcCodec.Name(RobotType.Scout), RpcCodec.Name(RobotType.Soldier), RpcCodec.Name(RobotType.Brute), RpcCodec.Name(RobotType.Marksman)));
            Assert.AreEqual("MEDKIT,AMMO_CRATE,WEAPON_CRATE", string.Join(",", RpcCodec.Name(PickupType.Medkit), RpcCodec.Name(PickupType.AmmoCrate), RpcCodec.Name(PickupType.WeaponCrate)));
            Assert.AreEqual("A,B,C,D", string.Join(",", RpcCodec.Name(DeviceTier.A), RpcCodec.Name(DeviceTier.B), RpcCodec.Name(DeviceTier.C), RpcCodec.Name(DeviceTier.D)));
        }
    }
}
