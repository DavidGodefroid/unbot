using System;
using Game.Core.Contracts;
using Game.Net.Json;
using NUnit.Framework;

namespace Game.Net.Tests
{
    /// <summary>Sorties des RPC : les textes lus sont les exemples exacts de docs/rpc.md et de l'annexe D.</summary>
    public sealed class RpcCodecResponseTests
    {
        public const string Profile = @"{ ""api_version"": ""1.0"", ""user_id"": ""uuid"", ""display_name"": ""Pseudo"",
          ""level"": 3, ""xp"": 1240, ""xp_next_level"": 1800,
          ""unlocked_weapons"": [ ""PISTOL"", ""ASSAULT_RIFLE"" ],
          ""best_streak"": 310, ""total_kills"": 57,
          ""excluded_from_leaderboards"": false }";

        public const string Cell = @"{ ""api_version"": ""1.0"", ""cell"": ""891f1d48a37ffff"", ""threat_level"": 3,
          ""period_ends_at"": ""2026-12-01T12:30:00Z"" }";

        public const string Encounter = @"{ ""api_version"": ""1.0"", ""encounter_id"": ""uuid"", ""seed"": 1234567890,
          ""threat_level"": 3, ""wave"": 1,
          ""robots"": [ { ""robot_id"": 1, ""type"": ""SOLDIER"" } ],
          ""pickups"": [ { ""pickup_id"": 1, ""type"": ""MEDKIT"" } ],
          ""expires_at"": ""2026-12-01T12:00:00Z"" }";

        public const string Reward = @"{ ""api_version"": ""1.0"", ""points"": 55, ""xp_total"": 1240, ""level"": 3,
          ""streak_score"": 310, ""multiplier"": 1.4, ""unlocked"": [ ""ASSAULT_RIFLE"" ] }";

        public const string CreatedSquad = @"{ ""api_version"": ""1.0"", ""match_id"": ""id.nakama"", ""join_token"": ""opaque"",
          ""join_token_expires_at"": ""2026-12-01T12:02:00Z"" }";

        public const string JoinedSquad = @"{ ""api_version"": ""1.0"", ""match_id"": ""id.nakama"" }";

        public const string Leaderboard = @"{ ""api_version"": ""1.0"", ""kind"": ""WEEKLY"",
          ""entries"": [ { ""rank"": 1, ""user_id"": ""uuid"", ""display_name"": ""Pseudo"", ""score"": 9120 } ],
          ""own"": { ""rank"": 42, ""user_id"": ""uuid"", ""display_name"": ""Moi"", ""score"": 1310 },
          ""next_cursor"": ""opaque"" }";

        private static readonly DateTimeOffset Noon = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        [Test]
        public void ReadsTheProfileExample()
        {
            PlayerProfile profile = RpcCodec.DecodeProfile(JsonValue.Parse(Profile));

            Assert.AreEqual("uuid", profile.UserId);
            Assert.AreEqual("Pseudo", profile.DisplayName);
            Assert.AreEqual(3, profile.Level);
            Assert.AreEqual(1240L, profile.Xp);
            Assert.AreEqual(1800L, profile.XpNextLevel);
            CollectionAssert.AreEqual(new[] { WeaponId.Pistol, WeaponId.AssaultRifle }, profile.UnlockedWeapons);
            Assert.AreEqual(310L, profile.BestStreak);
            Assert.AreEqual(57L, profile.TotalKills);
            Assert.IsFalse(profile.ExcludedFromLeaderboards);
            AssertRoundTrip(RpcCodec.Encode(profile), doc => RpcCodec.Encode(RpcCodec.DecodeProfile(doc)));
        }

        [Test]
        public void ProfileAtMaxLevelHasNoNextLevel()
        {
            PlayerProfile profile = RpcCodec.DecodeProfile(JsonValue.Parse(Profile.Replace("\"xp_next_level\": 1800,", string.Empty)));

            Assert.IsNull(profile.XpNextLevel);
            StringAssert.DoesNotContain("xp_next_level", RpcCodec.Encode(profile));
        }

        [Test]
        public void ReadsTheCellExample()
        {
            CellInfo cell = RpcCodec.DecodeCell(JsonValue.Parse(Cell));

            Assert.AreEqual("891f1d48a37ffff", cell.Cell);
            Assert.AreEqual(3, cell.ThreatLevel);
            Assert.AreEqual(Noon.AddMinutes(30), cell.PeriodEndsAt);
            AssertRoundTrip(RpcCodec.Encode(cell), doc => RpcCodec.Encode(RpcCodec.DecodeCell(doc)));
        }

        [Test]
        public void ReadsTheEncounterExample()
        {
            Encounter encounter = RpcCodec.DecodeEncounter(JsonValue.Parse(Encounter));

            Assert.AreEqual("uuid", encounter.EncounterId);
            Assert.AreEqual(1234567890UL, encounter.Seed);
            Assert.AreEqual(3, encounter.ThreatLevel);
            Assert.AreEqual(1, encounter.Wave);
            Assert.AreEqual(1, encounter.Robots.Count);
            Assert.AreEqual(1u, encounter.Robots[0].RobotId);
            Assert.AreEqual(RobotType.Soldier, encounter.Robots[0].Type);
            Assert.AreEqual(1u, encounter.Pickups[0].PickupId);
            Assert.AreEqual(PickupType.Medkit, encounter.Pickups[0].Type);
            Assert.IsNull(encounter.Pickups[0].Weapon);
            Assert.AreEqual(Noon, encounter.ExpiresAt);
            AssertRoundTrip(RpcCodec.Encode(encounter), doc => RpcCodec.Encode(RpcCodec.DecodeEncounter(doc)));
        }

        [Test]
        public void ReadsTheLargestSeedExactly()
        {
            Encounter encounter = RpcCodec.DecodeEncounter(JsonValue.Parse(Encounter.Replace("1234567890", "9223372036854775807")));

            Assert.AreEqual(9223372036854775807UL, encounter.Seed);
            StringAssert.Contains("\"seed\":9223372036854775807,", RpcCodec.Encode(encounter));
        }

        [Test]
        public void RefusesToWriteASeedOverSixtyThreeBits()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => RpcCodec.Encode(new Encounter { Seed = 1UL << 63 }));
        }

        [Test]
        public void WeaponCrateCarriesItsWeapon()
        {
            const string Crate = "{ \"pickup_id\": 2, \"type\": \"WEAPON_CRATE\", \"weapon\": \"SNIPER_RIFLE\" }";
            Encounter encounter = RpcCodec.DecodeEncounter(JsonValue.Parse(Encounter.Replace("\"pickups\": [", "\"pickups\": [" + Crate + ",")));

            Assert.AreEqual(PickupType.WeaponCrate, encounter.Pickups[0].Type);
            Assert.AreEqual(WeaponId.SniperRifle, encounter.Pickups[0].Weapon);
            AssertRoundTrip(RpcCodec.Encode(encounter), doc => RpcCodec.Encode(RpcCodec.DecodeEncounter(doc)));
        }

        [Test]
        public void ReadsTheRewardExample()
        {
            EncounterReward reward = RpcCodec.DecodeReward(JsonValue.Parse(Reward));

            Assert.AreEqual(55, reward.Points);
            Assert.AreEqual(1240L, reward.XpTotal);
            Assert.AreEqual(3, reward.Level);
            Assert.AreEqual(310L, reward.StreakScore);
            Assert.AreEqual(1.4f, reward.Multiplier);
            CollectionAssert.AreEqual(new[] { WeaponId.AssaultRifle }, reward.Unlocked);
            AssertRoundTrip(RpcCodec.Encode(reward), doc => RpcCodec.Encode(RpcCodec.DecodeReward(doc)));
        }

        [Test]
        public void ReadsBothSquadExamples()
        {
            SquadTicket host = RpcCodec.DecodeSquadTicket(JsonValue.Parse(CreatedSquad));
            SquadTicket guest = RpcCodec.DecodeSquadTicket(JsonValue.Parse(JoinedSquad));

            Assert.AreEqual("id.nakama", host.MatchId);
            Assert.AreEqual("opaque", host.JoinToken);
            Assert.AreEqual(Noon.AddMinutes(2), host.JoinTokenExpiresAt);
            Assert.AreEqual("id.nakama", guest.MatchId);
            Assert.AreEqual(string.Empty, guest.JoinToken);
            AssertRoundTrip(RpcCodec.Encode(host), doc => RpcCodec.Encode(RpcCodec.DecodeSquadTicket(doc)));
            AssertRoundTrip(RpcCodec.Encode(guest), doc => RpcCodec.Encode(RpcCodec.DecodeSquadTicket(doc)));
        }

        [Test]
        public void ReadsTheLeaderboardExample()
        {
            LeaderboardPage page = RpcCodec.DecodeLeaderboard(JsonValue.Parse(Leaderboard));

            Assert.AreEqual(LeaderboardKind.Weekly, page.Kind);
            Assert.AreEqual(1, page.Entries.Count);
            Assert.AreEqual(1L, page.Entries[0].Rank);
            Assert.AreEqual("Pseudo", page.Entries[0].DisplayName);
            Assert.AreEqual(9120L, page.Entries[0].Score);
            Assert.AreEqual(42L, page.Own.Rank);
            Assert.AreEqual("Moi", page.Own.DisplayName);
            Assert.AreEqual("opaque", page.NextCursor);
            AssertRoundTrip(RpcCodec.Encode(page), doc => RpcCodec.Encode(RpcCodec.DecodeLeaderboard(doc)));
        }

        [Test]
        public void UnrankedPlayerAndLastPage()
        {
            LeaderboardPage page = RpcCodec.DecodeLeaderboard(JsonValue.Parse("{\"kind\":\"BEST_STREAK\",\"entries\":[],\"next_cursor\":\"\"}"));

            Assert.AreEqual(LeaderboardKind.BestStreak, page.Kind);
            Assert.IsNull(page.Own);
            Assert.AreEqual(0, page.Entries.Count);
            Assert.AreEqual(string.Empty, page.NextCursor);
            AssertRoundTrip(RpcCodec.Encode(page), doc => RpcCodec.Encode(RpcCodec.DecodeLeaderboard(doc)));
        }

        private static void AssertRoundTrip(string json, Func<JsonValue, string> again)
        {
            Assert.AreEqual(json, again(JsonValue.Parse(json)));
        }
    }
}
