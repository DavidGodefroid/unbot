using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.World;
using Game.Core.Testing;

namespace Game.AR.Tests
{
    /// <summary>
    /// Les pièces des tests de conformité croisés : chacune est scannée une fois, puis
    /// <see cref="ArWorldGeometry"/> est comparé à <see cref="FakeWorldGeometry"/> sur la même
    /// pièce. Chaque pièce existe en deux poses :
    /// <list type="bullet">
    /// <item>« alignée » : exactement celle de <c>Game.Core</c>, session et jeu confondus. Ses
    /// faces tombent toutes sur des limites de voxel, le pire cas d'une grille : le bruit
    /// d'arrondi décide de quel côté tombe chaque mesure.</item>
    /// <item>« décalée » : boîtes déplacées de 3 et 7 cm et sol de la session à -1,33 m, la
    /// situation ordinaire d'un vrai lieu.</item>
    /// </list>
    /// </summary>
    internal sealed class ConformanceRoom
    {
        public const string Living = "salon";
        public const string Street = "rue";
        public const string Corridor = "couloir";
        public const float ShiftedFloor = -1.33f;

        static readonly Dictionary<string, ConformanceRoom> Cache = new Dictionary<string, ConformanceRoom>();

        ConformanceRoom(SyntheticScan scan)
        {
            Scan = scan;
            Stops = scan.ScanEverywhere();
            World = scan.BuildWorld();
        }

        public SyntheticScan Scan { get; }

        public FakeWorldGeometry Fake => Scan.Fake;

        public ArWorldGeometry World { get; }

        /// <summary>Positions d'où la pièce a été scannée, repère du jeu.</summary>
        public List<Vector3> Stops { get; }

        public static ConformanceRoom Get(string name, bool shifted)
        {
            string key = name + (shifted ? "+" : "");
            if (!Cache.TryGetValue(key, out ConformanceRoom room))
            {
                room = new ConformanceRoom(Create(name, shifted ? SyntheticScan.OffLattice : Vector3.Zero, shifted ? ShiftedFloor : 0f));
                Cache.Add(key, room);
            }

            return room;
        }

        public static SyntheticScan Create(string name, Vector3 offset, float floorHeight)
        {
            switch (name)
            {
                case Living:
                    return SyntheticScan.LivingRoom(offset, floorHeight);
                case Street:
                    return SyntheticScan.Street(offset, floorHeight);
                case Corridor:
                    return SyntheticScan.Corridor(offset, floorHeight);
                default:
                    throw new ArgumentException("Pièce inconnue : " + name);
            }
        }

        /// <summary>Point tiré dans le pavé de la pièce, entre deux hauteurs.</summary>
        public Vector3 RandomPoint(ref uint seed, float minY, float maxY)
        {
            float x = Scan.MinX + (Next(ref seed) * (Scan.MaxX - Scan.MinX));
            float y = minY + (Next(ref seed) * (maxY - minY));
            float z = Scan.MinZ + (Next(ref seed) * (Scan.MaxZ - Scan.MinZ));
            return new Vector3(x, y, z);
        }

        /// <summary>Réel dans [0 ; 1[ d'un générateur congruentiel local : mêmes tirages sous
        /// .NET et sous Unity.</summary>
        public static float Next(ref uint seed)
        {
            seed = (seed * 1664525u) + 1013904223u;
            return (seed >> 8) / 16777216f;
        }

        /// <summary>Vrai si une des huit cases voisines de celle du point, ou la sienne, n'est
        /// pas praticable dans la pièce de référence : la case touche un obstacle ou le bord du sol.</summary>
        public bool TouchesAnObstacle(Vector3 point)
        {
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!Fake.IsWalkable(point + new Vector3(dx * 0.2f, 0f, dz * 0.2f)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
