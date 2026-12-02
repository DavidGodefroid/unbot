using System;
using Game.Core.Contracts;
using Game.Net.Json;
using NUnit.Framework;
using Examples = Game.Net.Tests.RpcCodecResponseTests;

namespace Game.Net.Tests
{
    /// <summary>Rigueur de la lecture : graine exacte, champs inconnus ignorés, champ requis absent ou de
    /// mauvais type refusé, dates RFC 3339. Les exemples sont ceux de <see cref="RpcCodecResponseTests"/>.</summary>
    public sealed class RpcCodecStrictnessTests
    {
        private static readonly DateTimeOffset Noon = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        [TestCase("9223372036854775808")]
        [TestCase("-1")]
        [TestCase("1234567890.0")]
        [TestCase("1.23456789e9")]
        [TestCase("\"1234567890\"")]
        public void RejectsASeedThatIsNotASixtyThreeBitInteger(string seed)
        {
            JsonValue doc = JsonValue.Parse(Examples.Encounter.Replace("1234567890", seed));

            Assert.Throws<JsonFormatException>(() => RpcCodec.DecodeEncounter(doc));
        }

        /// <summary>Au-delà de 2^53, un <c>double</c> ne porte plus les entiers impairs : ces graines
        /// reviendraient changées si la lecture passait par lui.</summary>
        [TestCase("9007199254740993", 9007199254740993UL)]
        [TestCase("8857411770385458043", 8857411770385458043UL)]
        [TestCase("9223372036854775807", 9223372036854775807UL)]
        public void ReadsAnOddSeedBeyondTwoToTheFiftyThreeExactly(string seed, ulong expected)
        {
            JsonValue doc = JsonValue.Parse(Examples.Encounter.Replace("1234567890", seed));

            Assert.AreEqual(expected, RpcCodec.DecodeEncounter(doc).Seed);
            Assert.AreNotEqual(expected, (ulong)(double)expected, "le cas ne prouve rien si un double porte cette valeur");
        }

        [Test]
        public void UnknownFieldsAreIgnored()
        {
            string json = Examples.Encounter
                .Replace("\"wave\": 1,", "\"wave\": 1, \"future\": { \"x\": [1, null] }, \"SEED\": 5,")
                .Replace("\"type\": \"SOLDIER\"", "\"type\": \"SOLDIER\", \"hp\": 60");

            Encounter encounter = RpcCodec.DecodeEncounter(JsonValue.Parse(json));

            Assert.AreEqual(1234567890UL, encounter.Seed);
            Assert.AreEqual(RobotType.Soldier, encounter.Robots[0].Type);
        }

        [TestCase(Examples.Profile, "\"level\": 3,", "", "level")]
        [TestCase(Examples.Profile, "\"user_id\": \"uuid\",", "", "user_id")]
        [TestCase(Examples.Cell, "\"threat_level\": 3,", "", "threat_level")]
        [TestCase(Examples.Encounter, "\"seed\": 1234567890,", "", "seed")]
        [TestCase(Examples.Encounter, "\"robot_id\": 1,", "", "robot_id")]
        [TestCase(Examples.Encounter, "\"seed\"", "\"Seed\"", "seed")]
        [TestCase(Examples.Reward, "\"points\": 55,", "", "points")]
        [TestCase(Examples.JoinedSquad, "match_id", "matchId", "match_id")]
        [TestCase(Examples.Leaderboard, "\"kind\": \"WEEKLY\",", "", "kind")]
        public void MissingRequiredFieldIsNamedInTheError(string example, string removed, string replacement, string field)
        {
            JsonValue doc = JsonValue.Parse(example.Replace(removed, replacement));

            JsonFormatException error = Assert.Throws<JsonFormatException>(() => DecodeAny(example, doc));
            StringAssert.Contains(field, error.Message);
        }

        [TestCase(Examples.Profile, "\"level\": 3", "\"level\": \"3\"")]
        [TestCase(Examples.Profile, "\"PISTOL\"", "\"LASER\"")]
        [TestCase(Examples.Profile, "false", "0")]
        [TestCase(Examples.Cell, "2026-12-01T12:30:00Z", "2026-12-01 12:30:00")]
        [TestCase(Examples.Cell, "\"threat_level\": 3", "\"threat_level\": 3.5")]
        [TestCase(Examples.Encounter, "\"SOLDIER\"", "\"soldier\"")]
        [TestCase(Examples.Encounter, "\"robot_id\": 1", "\"robot_id\": -1")]
        [TestCase(Examples.Encounter, "\"robots\": [", "\"robots\": [ 3,")]
        [TestCase(Examples.Reward, "1.4", "\"1.4\"")]
        [TestCase(Examples.Leaderboard, "\"WEEKLY\"", "\"DAILY\"")]
        public void WrongTypeOrUnknownEnumerationIsRejected(string example, string before, string after)
        {
            JsonValue doc = JsonValue.Parse(example.Replace(before, after));

            Assert.Throws<JsonFormatException>(() => DecodeAny(example, doc));
        }

        [TestCase("2026-12-01T12:30:00Z", 0)]
        [TestCase("2026-12-01T12:30:00.5Z", 5000000)]
        [TestCase("2026-12-01T12:30:00.123456789Z", 1234567)]
        [TestCase("2026-12-01T13:30:00+01:00", 0)]
        [TestCase("2026-12-01T07:00:00-05:30", 0)]
        [TestCase("2026-12-01t12:30:00z", 0)]
        public void ReadsRfc3339Dates(string text, int ticks)
        {
            Assert.AreEqual(Noon.AddMinutes(30).AddTicks(ticks), RpcCodec.ParseDate(text));
            Assert.AreEqual(TimeSpan.Zero, RpcCodec.ParseDate(text).Offset);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("2026-12-01")]
        [TestCase("2026-12-01T12:30:00")]
        [TestCase("2026-12-01T12:30:00.Z")]
        [TestCase("2026-13-01T12:30:00Z")]
        [TestCase("2026-12-01T25:30:00Z")]
        [TestCase("2026-12-01T12:30:00+0100")]
        [TestCase("2026-12-01T12:30:00Zjunk")]
        [TestCase("01/12/2026 12:30:00")]
        public void RejectsWhatIsNotAnRfc3339Date(string text)
        {
            Assert.Throws<JsonFormatException>(() => RpcCodec.ParseDate(text));
        }

        /// <summary>Un décalage absurde ou un instant hors bornes une fois en UTC : erreur de format,
        /// jamais l'<see cref="ArgumentOutOfRangeException"/> de <see cref="DateTimeOffset"/>.</summary>
        [TestCase("2026-12-01T12:30:00+23:59")]
        [TestCase("2026-12-01T12:30:00-23:59")]
        [TestCase("2026-12-01T12:30:00+14:01")]
        [TestCase("2026-12-01T12:30:00-15:00")]
        [TestCase("2026-12-01T12:30:00+99:99")]
        [TestCase("0001-01-01T00:00:00+00:01")]
        [TestCase("9999-12-31T23:59:59.9999999-00:01")]
        public void AbsurdOffsetOrOutOfRangeInstantIsAFormatError(string text)
        {
            Assert.Throws<JsonFormatException>(() => RpcCodec.ParseDate(text));
            string cell = Examples.Cell.Replace("2026-12-01T12:30:00Z", text);
            StringAssert.Contains(text, cell);
            Assert.Throws<JsonFormatException>(() => RpcCodec.DecodeCell(JsonValue.Parse(cell)));
        }

        [TestCase("2026-12-02T02:30:00+14:00")]
        [TestCase("2026-11-30T22:30:00-14:00")]
        public void ReadsTheLargestRealOffsets(string text)
        {
            Assert.AreEqual(Noon.AddMinutes(30), RpcCodec.ParseDate(text));
        }

        [Test]
        public void ReadsTheBoundsOfTheCalendar()
        {
            Assert.AreEqual(DateTimeOffset.MinValue, RpcCodec.ParseDate("0001-01-01T00:00:00Z"));
            Assert.AreEqual(DateTimeOffset.MaxValue, RpcCodec.ParseDate("9999-12-31T23:59:59.9999999Z"));
            Assert.AreEqual(DateTimeOffset.MinValue, RpcCodec.ParseDate("0001-01-01T01:00:00+01:00"));
        }

        [Test]
        public void WritesDatesInUtc()
        {
            Assert.AreEqual("2026-12-01T12:30:00Z", RpcCodec.FormatDate(new DateTimeOffset(2026, 12, 1, 14, 30, 0, TimeSpan.FromHours(2))));
            Assert.AreEqual("2026-12-01T12:00:00.25Z", RpcCodec.FormatDate(Noon.AddMilliseconds(250)));
        }

        private static object DecodeAny(string example, JsonValue doc)
        {
            switch (example)
            {
                case Examples.Profile:
                    return RpcCodec.DecodeProfile(doc);
                case Examples.Cell:
                    return RpcCodec.DecodeCell(doc);
                case Examples.Encounter:
                    return RpcCodec.DecodeEncounter(doc);
                case Examples.Reward:
                    return RpcCodec.DecodeReward(doc);
                case Examples.Leaderboard:
                    return RpcCodec.DecodeLeaderboard(doc);
                default:
                    return RpcCodec.DecodeSquadTicket(doc);
            }
        }
    }
}
