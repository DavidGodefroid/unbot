using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Spawning;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.Spawning
{
    /// <summary>
    /// Placement en escouade dans la cour du banc d'escouade (<c>SquadArena</c> de <c>Game.Net</c>, PR #568) :
    /// 14 × 10 m entre quatre murs, coupée par un muret de 1,1 m derrière lequel quatre joueurs se tiennent debout.
    /// Le serveur retire un robot non placé au bout de 10 s (ADR 0008, point 4) : un robot que le placeur ne
    /// place pas du premier coup est en pratique perdu, puisque les caméras bougent peu entre deux essais.
    /// </summary>
    public class SquadYardPlacementTests
    {
        private const float Eye = 1.6f;

        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        /// <summary>Places des quatre joueurs (pieds), l'hôte d'abord, comme <c>SquadArena.Homes</c>.</summary>
        private static readonly Vector3[] Homes =
        {
            new Vector3(-0.5f, 0f, -3.2f), new Vector3(1.5f, 0f, -3.2f), new Vector3(-2.5f, 0f, -3.2f), new Vector3(3.2f, 0f, -3.0f),
        };

        /// <summary>Place à découvert devant le muret, celle du joueur imprudent (<c>SquadArena.Open</c>).</summary>
        private static readonly Vector3 Open = new Vector3(0.5f, 0f, -1.3f);

        public static FakeWorldGeometry Yard()
        {
            var yard = new FakeWorldGeometry(-7f, -4f, 7f, 6f);
            yard.AddWalls(2.5f);
            yard.AddBox(new Vector3(-6f, 0f, -2.2f), new Vector3(6f, 1.1f, -2.0f));
            yard.PlayerPosition = Camera(Homes[0]);
            return yard;
        }

        public static Vector3[] Cameras(bool exposed)
        {
            Vector3[] cameras = Homes.Select(Camera).ToArray();
            if (exposed)
            {
                cameras[3] = Camera(Open);
            }

            return cameras;
        }

        /// <summary>Groupe de douze robots, tous types permis, comme celui d'une escouade de quatre dans la cour.</summary>
        public static List<EncounterRobot> TwelveFor(FakeWorldGeometry yard, SeededRandom random)
        {
            var robots = new List<EncounterRobot>();
            GroupComposer.Compose(Config, SpawnBudget.TierFor(Config.Spawn, yard.PlayableArea), 60, 4, 3, false, random, robots);
            return robots;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Four_cameras_in_the_yard_place_the_whole_group(bool exposed)
        {
            FakeWorldGeometry yard = Yard();
            Vector3[] cameras = Cameras(exposed);
            AreaTierConfig tier = SpawnBudget.TierFor(Config.Spawn, yard.PlayableArea);
            for (ulong seed = 0; seed < 20; seed++)
            {
                var random = new SeededRandom(seed);
                List<EncounterRobot> robots = TwelveFor(yard, random);
                var placed = new List<RobotPlacement>();
                var unplaced = new List<EncounterRobot>();

                var counting = new CountingGeometry(yard);

                SpawnPlacer.Place(Config, robots, cameras, counting, random, placed, unplaced);

                // Mesuré sur ces 20 graines : avant #23, 160 robots placés sur 240 (6 au moins par groupe) sans le
                // joueur à découvert, 60 (3 au moins) avec lui ; après, 240 dans les deux cas.
                Assert.Equal(12, robots.Count);
                Assert.True(placed.Count >= (exposed ? tier.MinRobots : 12), $"graine {seed} : {placed.Count} placés sur 12");
                ReferenceTests.AssertRules(yard, placed, cameras, seed);

                // Coût borné comme en solo : deux listes de 256 points au plus. Mesuré : 1 039 appels à IsLineClear en
                // moyenne avant (1 470 au plus), 587 après (788 au plus) ; 122 avec le joueur à découvert.
                Assert.InRange(counting.Queries.Count, 1, 2);
                Assert.All(counting.Queries, query => Assert.Equal(SpawnPlacer.DefaultMaxCandidates, query.MaxResults));
                Assert.True(counting.LineClearCalls <= 2500, $"graine {seed} : {counting.LineClearCalls} appels");
            }
        }

        private static Vector3 Camera(Vector3 feet) => new Vector3(feet.X, Eye, feet.Z);
    }
}
