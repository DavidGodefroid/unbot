using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core.Contracts;
using Xunit;

namespace Game.Core.Tests
{
    /// <summary>Les énumérations de Game.Core gardent les numéros de proto/match.proto.</summary>
    public class ContractAlignmentTests
    {
        private static readonly string Proto = File.ReadAllText(FindRepoFile("proto/match.proto"));

        [Theory]
        [InlineData("WeaponId", typeof(WeaponId), "")]
        [InlineData("RobotType", typeof(RobotType), "")]
        [InlineData("RobotState", typeof(RobotState), "")]
        [InlineData("PlayerStatus", typeof(PlayerStatus), "")]
        [InlineData("PickupType", typeof(PickupType), "")]
        [InlineData("MatchPhase", typeof(MatchPhase), "")]
        [InlineData("OpCode", typeof(MatchOpCode), "OP_CODE_")]
        public void Enum_values_match_proto(string protoEnum, Type coreEnum, string prefix)
        {
            Dictionary<string, int> expected = ParseEnum(protoEnum)
                .ToDictionary(kv => Normalize(kv.Key.Substring(prefix.Length)), kv => kv.Value);
            Dictionary<string, int> actual = Enum.GetNames(coreEnum)
                .ToDictionary(Normalize, name => (int)Enum.Parse(coreEnum, name));

            Assert.Equal(expected.OrderBy(kv => kv.Value), actual.OrderBy(kv => kv.Value));
        }

        [Fact]
        public void Every_opcode_has_one_message_type()
        {
            List<MatchOpCode> codes = typeof(IMatchMessage).Assembly.GetTypes()
                .Where(t => typeof(IMatchMessage).IsAssignableFrom(t) && !t.IsAbstract)
                .Select(t => ((IMatchMessage)Activator.CreateInstance(t)!).OpCode)
                .OrderBy(c => c)
                .ToList();

            IEnumerable<MatchOpCode> expected = Enum.GetValues<MatchOpCode>().Where(c => c != MatchOpCode.Unspecified);
            Assert.Equal(expected, codes);
        }

        [Fact]
        public void Backend_result_carries_value_or_error()
        {
            BackendResult<CellInfo> ok = BackendResult<CellInfo>.Success(new CellInfo { ThreatLevel = 3 });
            BackendResult<CellInfo> ko = BackendResult<CellInfo>.Failure(BackendErrorCode.RateLimited, "trop de demandes");

            Assert.True(ok.IsSuccess);
            Assert.Equal(3, ok.Value!.ThreatLevel);
            Assert.False(ko.IsSuccess);
            Assert.Null(ko.Value);
            Assert.Equal(BackendErrorCode.RateLimited, ko.Error);
            Assert.Equal("trop de demandes", ko.Message);
            Assert.Throws<ArgumentException>(() => BackendResult<CellInfo>.Failure(BackendErrorCode.None));
            Assert.Throws<ArgumentNullException>(() => BackendResult<CellInfo>.Success(null!));
        }

        [Fact]
        public void Pose_forward_is_local_plus_z()
        {
            var pose = new Pose(new System.Numerics.Vector3(1, 2, 3), System.Numerics.Quaternion.Identity);

            Assert.Equal(System.Numerics.Vector3.UnitZ, pose.Forward);
            Assert.Equal(new System.Numerics.Vector3(1, 2, 3), pose.Position);
        }

        [Fact]
        public void Query_and_hit_structs_keep_their_arguments()
        {
            var a = new System.Numerics.Vector3(1, 0, 2);
            var b = new System.Numerics.Vector3(4, 1, 6);
            var spawn = new SpawnQuery(a, 3f, 8f, 0.5f, true, 6);
            var cover = new CoverQuery(a, 4f, b, 1f, 5);
            var hit = new GeometryHit(b, 5.5f);
            var received = new ReceivedMatchMessage("u1", new PickupClaimMessage { PickupId = 7 });

            Assert.Equal((a, 3f, 8f, 0.5f, true, 6), (spawn.Around, spawn.MinDistance, spawn.MaxDistance, spawn.ObstacleClearance, spawn.PreferOutOfSight, spawn.MaxResults));
            Assert.Equal((a, 4f, b, 1f, 5), (cover.Around, cover.Radius, cover.Threat, cover.ProbeHeight, cover.MaxResults));
            Assert.Equal((b, 5.5f), (hit.Point, hit.Distance));
            Assert.Equal("u1", received.SenderUserId);
            Assert.Equal(MatchOpCode.PickupClaim, received.Message.OpCode);
        }

        private static Dictionary<string, int> ParseEnum(string name)
        {
            Match block = Regex.Match(Proto, @"enum\s+" + name + @"\s*\{(?<body>[^}]*)\}");
            Assert.True(block.Success, $"enum {name} absent de match.proto");
            return Regex.Matches(block.Groups["body"].Value, @"(?<k>[A-Z0-9_]+)\s*=\s*(?<v>\d+)\s*;")
                .ToDictionary(m => m.Groups["k"].Value, m => int.Parse(m.Groups["v"].Value, System.Globalization.CultureInfo.InvariantCulture));
        }

        private static string Normalize(string name)
        {
            return name.Replace("_", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        }

        private static string FindRepoFile(string relative)
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, relative)))
            {
                dir = dir.Parent;
            }

            Assert.True(dir != null, $"{relative} introuvable depuis {AppContext.BaseDirectory}");
            return Path.Combine(dir!.FullName, relative);
        }
    }
}
