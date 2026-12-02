using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.Tiers;
using Game.AR.World;

namespace Game.AR.Tests
{
    /// <summary>
    /// Une même pièce vue par les trois niveaux d'appareil (spec, section 4) :
    /// <list type="bullet">
    /// <item>A : profondeur jusqu'à 8 m (annexe E), scan d'images de profondeur synthétiques ;</item>
    /// <item>B : même scan, profondeur coupée à <see cref="BDepth"/> (« portée plus courte » :
    /// HYPOTHÈSE, la portée réelle de l'ARCore Depth API est à mesurer sur appareil) ;</item>
    /// <item>C : aucune profondeur, la grille vient des plans que rendrait une détection de plans
    /// (<see cref="PlaneVoxelizer"/>).</item>
    /// </list>
    /// Détection de plans simulée : une face de boîte marquée « détectable » donne un plan si ses
    /// deux côtés font au moins <see cref="MinPlaneSide"/> ; un passant ou un objet bas n'en
    /// donne aucun. Ces deux règles décrivent le banc, pas le code du jeu.
    /// </summary>
    internal sealed class TierScene
    {
        public const float BDepth = 5f;
        public const float MinPlaneSide = 0.5f;

        readonly List<(Vector3 Min, Vector3 Max, bool Planes)> _boxes = new List<(Vector3, Vector3, bool)>();

        public TierScene(float minX, float minZ, float maxX, float maxZ, Vector3 player, float floorHeight = -1.3f)
        {
            A = SyntheticScan.Floor(minX, minZ, maxX, maxZ, floorHeight);
            B = SyntheticScan.Floor(minX, minZ, maxX, maxZ, floorHeight, new OccupancySettings { MaxDepth = BDepth });
            A.Fake.PlayerPosition = player;
            B.Fake.PlayerPosition = player;
            const float Wall = 0.2f;
            AddBox(new Vector3(minX - Wall, 0f, minZ - Wall), new Vector3(minX, 2.5f, maxZ + Wall), true);
            AddBox(new Vector3(maxX, 0f, minZ - Wall), new Vector3(maxX + Wall, 2.5f, maxZ + Wall), true);
            AddBox(new Vector3(minX, 0f, minZ - Wall), new Vector3(maxX, 2.5f, minZ), true);
            AddBox(new Vector3(minX, 0f, maxZ), new Vector3(maxX, 2.5f, maxZ + Wall), true);
        }

        /// <summary>Niveau A : profondeur jusqu'à 8 m.</summary>
        public SyntheticScan A { get; }

        /// <summary>Niveau B : profondeur jusqu'à <see cref="BDepth"/>.</summary>
        public SyntheticScan B { get; }

        public float FloorHeight => A.FloorHeight;

        /// <summary>Ajoute une boîte (repère du jeu) aux deux scans et, si <paramref name="planes"/>,
        /// à la détection de plans du niveau C.</summary>
        public void AddBox(Vector3 min, Vector3 max, bool planes)
        {
            A.AddBox(min, max);
            B.AddBox(min, max);
            _boxes.Add((min, max, planes));
        }

        /// <summary>Plans verticaux et horizontaux (sol compris) qu'une détection de plans
        /// rendrait, repère de la session.</summary>
        public (List<VerticalPlane> Vertical, List<HorizontalPlane> Horizontal) DetectPlanes()
        {
            var vertical = new List<VerticalPlane>();
            var horizontal = new List<HorizontalPlane> { A.FloorPlane };
            float floor = FloorHeight;
            foreach ((Vector3 min, Vector3 max, bool planes) in _boxes)
            {
                if (!planes)
                {
                    continue;
                }

                Vector3 size = max - min;
                (float bottom, float top) = (min.Y + floor, max.Y + floor);
                if (size.Y >= MinPlaneSide && size.X >= MinPlaneSide)
                {
                    vertical.Add(VerticalPlane.Rectangle(new Vector3(min.X, 0f, min.Z), new Vector3(max.X, 0f, min.Z), bottom, top, -Vector3.UnitZ));
                    vertical.Add(VerticalPlane.Rectangle(new Vector3(min.X, 0f, max.Z), new Vector3(max.X, 0f, max.Z), bottom, top, Vector3.UnitZ));
                }

                if (size.Y >= MinPlaneSide && size.Z >= MinPlaneSide)
                {
                    vertical.Add(VerticalPlane.Rectangle(new Vector3(min.X, 0f, min.Z), new Vector3(min.X, 0f, max.Z), bottom, top, -Vector3.UnitX));
                    vertical.Add(VerticalPlane.Rectangle(new Vector3(max.X, 0f, min.Z), new Vector3(max.X, 0f, max.Z), bottom, top, Vector3.UnitX));
                }

                if (size.X >= MinPlaneSide && size.Z >= MinPlaneSide)
                {
                    horizontal.Add(HorizontalPlane.FromBounds(top, min.X, min.Z, max.X, max.Z));
                }
            }

            return (vertical, horizontal);
        }

        /// <summary>Géométrie du niveau C : grille faite des plans détectés, sol de la pièce.</summary>
        public ArWorldGeometry BuildC()
        {
            (List<VerticalPlane> vertical, List<HorizontalPlane> horizontal) = DetectPlanes();
            var grid = new OccupancyGrid();
            var points = new List<Vector3>();
            new PlaneVoxelizer().Voxelize(vertical, horizontal, A.PlayerInSession, points, out _);
            grid.ReplaceAll(points);
            grid.Publish();
            var world = new ArWorldGeometry(grid.Snapshot);
            world.SetPlayer(A.PlayerInSession);
            world.Rebuild(horizontal);
            return world;
        }
    }
}
