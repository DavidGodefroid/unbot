using System.Numerics;
using System.Threading;
using Game.AR.Occupancy;
using Game.Core.Contracts;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Tests obligatoires de l'annexe G : mur, obstacle qui apparaît, obstacle qui disparaît.
    /// Les images de profondeur sont rendues depuis un <see cref="FakeWorldGeometry"/>, qui
    /// sert aussi de référence pour comparer les requêtes.
    /// </summary>
    public sealed class OccupancySceneTests
    {
        const int Width = 256;
        const int Height = 192;
        const float Focal = 212f;
        const float Voxel = 0.1f;
        const float Slack = 1e-3f;

        // Lignes de requête décalées de 5 cm des limites de voxel, pour ne pas dépendre de l'arrondi.
        static readonly Pose Camera = new Pose(new Vector3(0f, 1.5f, 0f), Quaternion.Identity);
        static readonly Vector3 Eye = new Vector3(0.05f, 1.55f, 0.05f);
        static readonly Vector3 BeforeWall = new Vector3(0.05f, 1.55f, 1.85f);
        static readonly Vector3 BehindWall = new Vector3(0.05f, 1.55f, 3f);

        FakeWorldGeometry _world;
        OccupancyGrid _grid;

        [SetUp]
        public void BuildRoomWithAWallAtTwoMetres()
        {
            _world = new FakeWorldGeometry(-5f, -5f, 5f, 5f);
            _world.AddBox(new Vector3(-4f, 0f, 2f), new Vector3(4f, 3f, 2.2f));
            _grid = new OccupancyGrid();
        }

        /// <summary>Rend l'image de profondeur que verrait une caméra sténopé dans le monde de test.</summary>
        static DepthFrame Render(FakeWorldGeometry world, Pose pose)
        {
            var depth = new float[Width * Height];
            for (int v = 0; v < Height; v++)
            {
                for (int u = 0; u < Width; u++)
                {
                    var ray = new Vector3((u + 0.5f - (Width / 2f)) / Focal, -(v + 0.5f - (Height / 2f)) / Focal, 1f);
                    float scale = ray.Length();
                    Vector3 direction = Vector3.Transform(ray / scale, pose.Rotation);
                    bool hit = world.Raycast(pose.Position, direction, 50f, out GeometryHit found);
                    depth[(v * Width) + u] = hit ? found.Distance / scale : 0f;
                }
            }

            return new DepthFrame(depth, null, Width, Height, Focal, Focal, Width / 2f, Height / 2f, pose);
        }

        void See(int images)
        {
            DepthFrame frame = Render(_world, Camera);
            for (int n = 0; n < images; n++)
            {
                _grid.Integrate(frame);
            }

            _grid.Publish();
        }

        [Test]
        public void WallIsFullAfterThreeImagesAndMatchesTheReferenceWorld()
        {
            See(2);
            Assert.IsTrue(_grid.Snapshot.IsLineClear(Eye, BehindWall), "deux images ne suffisent pas");
            See(1);
            OccupancySnapshot snapshot = _grid.Snapshot;

            // Toute la partie du mur vue par la caméra est pleine (face en z = 2 : voxel 19 ou 20).
            for (float x = -1.05f; x < 1.1f; x += Voxel)
            {
                for (float y = 0.75f; y < 2.3f; y += Voxel)
                {
                    bool full = snapshot.IsOccupied(new Vector3(x, y, 1.95f)) || snapshot.IsOccupied(new Vector3(x, y, 2.05f));
                    Assert.IsTrue(full, "mur vide en x = " + x + ", y = " + y);
                    Assert.IsFalse(snapshot.IsOccupied(new Vector3(x, y, 1.75f)), "plein devant le mur");
                }
            }

            // Le rayon touche à 2 m à un voxel près, comme dans le monde de référence.
            for (float x = -0.4f; x <= 0.4f; x += 0.2f)
            {
                Vector3 direction = Vector3.Normalize(new Vector3(x, 0.1f, 1f));
                Assert.IsTrue(snapshot.Raycast(Camera.Position, direction, 10f, out GeometryHit hit));
                Assert.IsTrue(_world.Raycast(Camera.Position, direction, 10f, out GeometryHit expected));
                Assert.That(hit.Distance, Is.EqualTo(expected.Distance).Within(Voxel * 1.5f), "direction x = " + x);
            }

            Assert.IsTrue(snapshot.Raycast(Camera.Position, Vector3.UnitZ, 10f, out GeometryHit front));
            Assert.That(front.Distance, Is.EqualTo(2f).Within(Voxel + Slack));

            Assert.IsFalse(snapshot.IsLineClear(Eye, BehindWall), "à travers le mur");
            Assert.IsFalse(snapshot.IsLineClear(BehindWall, Eye));
            Assert.IsFalse(_world.IsLineClear(Eye, BehindWall), "référence");
            Assert.IsTrue(snapshot.IsLineClear(new Vector3(-0.95f, 1.55f, 1.75f), new Vector3(0.95f, 1.25f, 1.75f)), "le long du mur");
            Assert.IsTrue(snapshot.IsLineClear(Eye, new Vector3(0.65f, 1.25f, 1.65f)), "devant le mur");
        }

        [Test]
        public void ObstacleThatAppearsIsFullAfterThreeImagesAndCutsTheLine()
        {
            See(8);
            Assert.IsTrue(_grid.Snapshot.IsLineClear(Eye, BeforeWall));

            _world.AddBox(new Vector3(-0.3f, 0f, 1.2f), new Vector3(0.3f, 1.9f, 1.5f));
            See(2);
            Assert.IsTrue(_grid.Snapshot.IsLineClear(Eye, BeforeWall), "deux images ne suffisent pas");
            See(1);
            Assert.IsFalse(_grid.Snapshot.IsLineClear(Eye, BeforeWall));
            Assert.IsFalse(_world.IsLineClear(Eye, BeforeWall), "référence");
            Assert.IsTrue(_grid.Snapshot.Raycast(Eye, Vector3.UnitZ, 10f, out GeometryHit hit));
            Assert.That(hit.Distance, Is.EqualTo(1.15f).Within(Voxel + Slack));
            Assert.IsTrue(_grid.Snapshot.IsLineClear(Eye, new Vector3(0.95f, 1.55f, 1.85f)), "à côté de la boîte");
        }

        [Test]
        public void ObstacleThatDisappearsIsEmptiedInSixImages()
        {
            See(8);
            int box = _world.AddBox(new Vector3(-0.3f, 0f, 1.2f), new Vector3(0.3f, 1.9f, 1.5f));
            See(8);
            Assert.IsFalse(_grid.Snapshot.IsLineClear(Eye, BeforeWall));

            // Compteurs au plafond 8 ; chaque image les baisse de 1 ; plein jusqu'à 3. Il faut
            // donc 8 - 3 + 1 = 6 images pour que la boîte disparaisse.
            var settings = new OccupancySettings();
            int needed = settings.CounterMax - settings.FullThreshold + 1;
            Assert.AreEqual(6, needed);
            Assert.IsTrue(_world.RemoveBox(box));
            See(needed - 1);
            Assert.IsFalse(_grid.Snapshot.IsLineClear(Eye, BeforeWall), "encore pleine après 5 images");
            See(1);
            Assert.IsTrue(_grid.Snapshot.IsLineClear(Eye, BeforeWall), "vidée à la sixième image");
            Assert.IsTrue(_world.IsLineClear(Eye, BeforeWall), "référence");
            Assert.IsFalse(_grid.Snapshot.IsLineClear(Eye, BehindWall), "le mur, lui, reste");
            Assert.IsTrue(_grid.Snapshot.Raycast(Eye, Vector3.UnitZ, 10f, out GeometryHit hit));
            Assert.That(hit.Distance, Is.EqualTo(1.95f).Within(Voxel + Slack));
        }

        [Test]
        public void SnapshotQueriesAreNotAffectedByAnIntegrationInProgress()
        {
            See(3);
            OccupancySnapshot snapshot = _grid.Snapshot;
            Assert.IsTrue(snapshot.Raycast(Eye, Vector3.UnitZ, 10f, out GeometryHit before));

            // Un autre thread intègre en boucle des images où une boîte cache le mur, pendant
            // que celui-ci interroge l'instantané.
            _world.AddBox(new Vector3(-0.3f, 0f, 1.2f), new Vector3(0.3f, 1.9f, 1.5f));
            DepthFrame withBox = Render(_world, Camera);
            int integrated = 0;
            var worker = new Thread(() =>
            {
                for (int n = 0; n < 40; n++)
                {
                    _grid.Integrate(withBox);
                    Interlocked.Increment(ref integrated);
                }
            });
            worker.Start();
            int queries = 0;
            while (worker.IsAlive || queries == 0)
            {
                Assert.IsTrue(snapshot.Raycast(Eye, Vector3.UnitZ, 10f, out GeometryHit during));
                Assert.AreEqual(before.Distance, during.Distance);
                Assert.IsTrue(snapshot.IsLineClear(Eye, BeforeWall));
                Assert.IsFalse(snapshot.IsOccupied(new Vector3(0.05f, 1.55f, 1.25f)));
                queries++;
            }

            worker.Join();
            Assert.AreEqual(40, integrated);
            Assert.IsTrue(snapshot.IsLineClear(Eye, BeforeWall), "toujours l'ancien état avant Publish");
            Assert.IsTrue(_grid.Publish());
            Assert.IsFalse(snapshot.IsLineClear(Eye, BeforeWall), "la boîte n'apparaît qu'à la publication");
        }
    }
}
