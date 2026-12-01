using System;
using System.Numerics;
using Game.AR.Occupancy;
using Game.Core.Contracts;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Scènes en mouvement : passant, mur vu en biais, caméra mobile. Les images de profondeur
    /// (80 × 60, bruit uniforme de ± 0,5 cm) sont rendues depuis un <see cref="FakeWorldGeometry"/>
    /// qui sert de référence. Le bruit vient d'un générateur congruentiel local, pour que les
    /// résultats soient les mêmes sous .NET et sous Unity. Les parts d'images exigées sont
    /// fixées un peu sous les valeurs mesurées, rappelées dans chaque test.
    /// </summary>
    public sealed class OccupancyMotionTests
    {
        const int Columns = 80;
        const int Rows = 60;
        const float Focal = 66.25f;
        const float Noise = 0.005f;
        const float Voxel = 0.1f;
        const float WalkingSpeed = 1.4f;

        static readonly Vector3 PasserBy = new Vector3(0.5f, 1.8f, 0.3f);

        FakeWorldGeometry _world;
        OccupancyGrid _grid;
        uint _noiseState;

        [SetUp]
        public void BuildEmptyGround()
        {
            _world = new FakeWorldGeometry(-8f, -3f, 8f, 10f);
            _grid = new OccupancyGrid();
            _noiseState = 20261201u;
        }

        static Pose LookingFrom(Vector3 position, float yawDegrees)
        {
            return new Pose(position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDegrees * MathF.PI / 180f));
        }

        /// <summary>Bruit uniforme dans [-1, 1[ : générateur congruentiel de Numerical Recipes.</summary>
        float NextNoise()
        {
            _noiseState = unchecked((_noiseState * 1664525u) + 1013904223u);
            return ((_noiseState >> 8) / 8388608f) - 1f;
        }

        void See(Pose pose)
        {
            var depth = new float[Columns * Rows];
            for (int v = 0; v < Rows; v++)
            {
                for (int u = 0; u < Columns; u++)
                {
                    var ray = new Vector3((u + 0.5f - (Columns / 2f)) / Focal, -(v + 0.5f - (Rows / 2f)) / Focal, 1f);
                    float scale = ray.Length();
                    Vector3 direction = Vector3.Transform(ray / scale, pose.Rotation);
                    bool hit = _world.Raycast(pose.Position, direction, 50f, out GeometryHit found);
                    depth[(v * Columns) + u] = hit ? (found.Distance / scale) + (Noise * NextNoise()) : 0f;
                }
            }

            _grid.Integrate(new DepthFrame(depth, null, Columns, Rows, Focal, Focal, Columns / 2f, Rows / 2f, pose));
            _grid.Publish();
        }

        int AddPasserBy(float centerX, float frontZ)
        {
            return _world.AddBox(
                new Vector3(centerX - (PasserBy.X / 2f), 0f, frontZ),
                new Vector3(centerX + (PasserBy.X / 2f), PasserBy.Y, frontZ + PasserBy.Z));
        }

        /// <summary>Passant qui avance vers la caméra de 5,5 m à 1,2 m : part des images où la
        /// grille coupe la ligne (la référence la coupe à chaque image), puis nombre d'images pour
        /// que la ligne se dégage une fois le passant parti.</summary>
        void Approach(float hertz, out float cutWhenBlocked, out int imagesToClear)
        {
            Pose camera = LookingFrom(new Vector3(0f, 1.5f, 0f), 0f);
            var eye = new Vector3(0.05f, 1.25f, 0.05f);
            var behind = new Vector3(0.05f, 1.25f, 7.05f);
            _world.AddBox(new Vector3(-6f, 0f, 7.5f), new Vector3(6f, 3f, 7.7f));
            See(camera);
            Assert.IsTrue(_grid.Snapshot.IsLineClear(eye, behind), "ligne dégagée avant le passant");

            const float Start = 5.5f;
            const float End = 1.2f;
            int images = (int)((Start - End) / WalkingSpeed * hertz) + 1;
            int cut = 0;
            int box = 0;
            for (int n = 0; n < images; n++)
            {
                box = AddPasserBy(0f, Start - (n * WalkingSpeed / hertz));
                Assert.IsFalse(_world.IsLineClear(eye, behind), "référence");
                See(camera);
                cut += _grid.Snapshot.IsLineClear(eye, behind) ? 0 : 1;
                if (n < images - 1)
                {
                    _world.RemoveBox(box);
                }
            }

            cutWhenBlocked = (float)cut / images;
            _world.RemoveBox(box);
            imagesToClear = 0;
            while (!_grid.Snapshot.IsLineClear(eye, behind) && imagesToClear < 30)
            {
                See(camera);
                imagesToClear++;
            }
        }

        // Mesuré : 0,979 à 15 Hz, 0,989 à 30 Hz, 0,995 à 60 Hz (seule la première image, à 5,5 m,
        // ne donne pas trois mesures dans un même voxel) ; ligne dégagée 2 ou 3 images après son départ.
        [TestCase(15f)]
        [TestCase(30f)]
        [TestCase(60f)]
        public void PasserByWalkingTowardsTheCameraCutsTheLineBehindThem(float hertz)
        {
            Approach(hertz, out float cutWhenBlocked, out int imagesToClear);
            Assert.That(cutWhenBlocked, Is.GreaterThanOrEqualTo(0.95f), "part des images où la ligne est coupée");
            Assert.That(imagesToClear, Is.LessThanOrEqualTo(4), "images pour dégager la ligne après son départ");
        }

        // Mesuré : coupée 1,00 des images où il est sur la ligne ; coupée à tort 0,026 (15 Hz),
        // 0,013 (30 et 60 Hz) des autres images, juste après son passage.
        [TestCase(15f)]
        [TestCase(30f)]
        [TestCase(60f)]
        public void PasserByCrossingSidewaysCutsTheLineOnlyWhileInTheWay(float hertz)
        {
            Pose camera = LookingFrom(new Vector3(0f, 1.5f, 0f), 0f);
            var eye = new Vector3(0.05f, 1.25f, 0.05f);
            var behind = new Vector3(0.05f, 1.25f, 7.05f);
            _world.AddBox(new Vector3(-6f, 0f, 7.5f), new Vector3(6f, 3f, 7.7f));
            See(camera);

            const float Start = -2f;
            const float End = 2f;
            int images = (int)((End - Start) / WalkingSpeed * hertz) + 1;
            int blocked = 0;
            int cutWhenBlocked = 0;
            int clear = 0;
            int cutWhenClear = 0;
            for (int n = 0; n < images; n++)
            {
                int box = AddPasserBy(Start + (n * WalkingSpeed / hertz), 3f);
                bool reference = !_world.IsLineClear(eye, behind);
                See(camera);
                bool cut = !_grid.Snapshot.IsLineClear(eye, behind);
                blocked += reference ? 1 : 0;
                cutWhenBlocked += reference && cut ? 1 : 0;
                clear += reference ? 0 : 1;
                cutWhenClear += !reference && cut ? 1 : 0;
                _world.RemoveBox(box);
            }

            Assert.That(blocked, Is.GreaterThan(3), "le passant doit rester assez d'images sur la ligne");
            Assert.That((float)cutWhenBlocked / blocked, Is.GreaterThanOrEqualTo(0.95f), "ligne coupée quand il est dessus");
            Assert.That((float)cutWhenClear / clear, Is.LessThanOrEqualTo(0.05f), "ligne coupée à tort");
        }

        /// <summary>Part pleine de la bande de mur x ∈ [fromX, toX], y ∈ [1 ; 2], dont la face est en
        /// z = <paramref name="faceZ"/> (sur une limite de voxel : le bruit répartit les mesures
        /// entre les deux couches voisines, l'une ou l'autre suffit).</summary>
        float FullShareOfWall(float fromX, float toX, float faceZ = 2f)
        {
            int cells = 0;
            int full = 0;
            for (float x = fromX; x <= toX; x += Voxel)
            {
                for (float y = 1.05f; y < 2f; y += Voxel)
                {
                    cells++;
                    bool isFull = _grid.Snapshot.IsOccupied(new Vector3(x, y, faceZ - 0.05f)) || _grid.Snapshot.IsOccupied(new Vector3(x, y, faceZ + 0.05f));
                    full += isFull ? 1 : 0;
                }
            }

            return (float)full / cells;
        }

        [Test]
        public void WallSeenAtAnAngleIsFull()
        {
            // Caméra à 1,5 m du mur, tournée de 50° : l'incidence va de 19° à 81° dans le champ.
            _world.AddBox(new Vector3(-8f, 0f, 2f), new Vector3(8f, 3f, 2.2f));
            Pose camera = LookingFrom(new Vector3(-1.5f, 1.5f, 0.5f), 50f);
            for (int image = 0; image < 5; image++)
            {
                See(camera);
            }

            // Mesuré : 1,00 jusqu'à 45° d'incidence (x de -0,95 à 0), 0,994 de 45° à 65° (x de 0 à
            // 1,7), 0,40 de 65° à 75°. Limite connue de l'annexe E : en incidence rasante, les
            // rayons qui vont plus loin sur le mur traversent ses voxels et les vident.
            Assert.That(FullShareOfWall(-0.95f, 0f), Is.GreaterThanOrEqualTo(0.98f), "incidence de 19° à 45°");
            Assert.That(FullShareOfWall(0.05f, 1.7f), Is.GreaterThanOrEqualTo(0.95f), "incidence de 45° à 65°");
            Assert.That(FullShareOfWall(1.75f, 4f), Is.GreaterThanOrEqualTo(0.25f), "incidence de 65° à 75°");
            AssertRaysMatchTheReference(camera, 0.85f);
        }

        [Test]
        public void WallBuiltFromTheFrontStaysFullWhenSeenAtAnAngle()
        {
            _world.AddBox(new Vector3(-8f, 0f, 2f), new Vector3(8f, 3f, 2.2f));
            Pose front = LookingFrom(new Vector3(0f, 1.5f, 0f), 0f);
            for (int image = 0; image < 5; image++)
            {
                See(front);
            }

            Assert.AreEqual(1f, FullShareOfWall(-0.95f, 0.95f), "construit de face");
            Pose side = LookingFrom(new Vector3(-2.5f, 1.5f, 1f), 65f);
            for (int image = 0; image < 20; image++)
            {
                See(side);
                // Mesuré : 1,00 à chacune des 20 images vues à 65° d'incidence.
                Assert.That(FullShareOfWall(-0.95f, 0.95f), Is.GreaterThanOrEqualTo(0.98f), "image de biais " + image);
            }

            Assert.IsFalse(_grid.Snapshot.IsLineClear(new Vector3(0.05f, 1.55f, 1f), new Vector3(0.05f, 1.55f, 3f)));
        }

        [Test]
        public void MovingCameraKeepsTheWallAndTheFreeSpaceInFrontOfIt()
        {
            // La caméra se déplace de 2 m le long du mur en pivotant de -20° à +20°, à 30 Hz.
            _world.AddBox(new Vector3(-8f, 0f, 2.5f), new Vector3(8f, 3f, 2.7f));
            const int Images = 45;
            int agreeing = 0;
            for (int n = 0; n < Images; n++)
            {
                float t = (float)n / (Images - 1);
                Pose camera = LookingFrom(new Vector3(-1f + (2f * t), 1.5f, 0f), -20f + (40f * t));
                See(camera);
                Vector3 forward = camera.Forward;
                Assert.IsTrue(_world.Raycast(camera.Position, forward, 10f, out GeometryHit expected));
                bool hit = _grid.Snapshot.Raycast(camera.Position, forward, 10f, out GeometryHit found);
                agreeing += hit && MathF.Abs(found.Point.Z - expected.Point.Z) <= 1.5f * Voxel ? 1 : 0;
                Vector3 beforeWall = camera.Position + (forward * (expected.Distance - 0.5f));
                Assert.IsFalse(_grid.Snapshot.IsOccupied(beforeWall), "plein devant le mur, image " + n);
            }

            // Mesuré : 1,00 et 1,00.
            Assert.That((float)agreeing / Images, Is.GreaterThanOrEqualTo(0.95f), "rayon central conforme à la référence");
            Assert.That(FullShareOfWall(-0.95f, 0.95f, 2.5f), Is.GreaterThanOrEqualTo(0.98f), "mur plein à la fin");
        }

        void AssertRaysMatchTheReference(Pose camera, float minimumShare)
        {
            int rays = 0;
            int agreeing = 0;
            for (float x = -0.3f; x <= 0.31f; x += 0.1f)
            {
                Vector3 direction = Vector3.Transform(Vector3.Normalize(new Vector3(x, 0.05f, 1f)), camera.Rotation);
                Assert.IsTrue(_world.Raycast(camera.Position, direction, 20f, out GeometryHit expected));
                bool hit = _grid.Snapshot.Raycast(camera.Position, direction, 20f, out GeometryHit found);
                rays++;
                agreeing += hit && MathF.Abs(found.Point.Z - expected.Point.Z) <= 1.5f * Voxel ? 1 : 0;
            }

            Assert.That((float)agreeing / rays, Is.GreaterThanOrEqualTo(minimumShare), "rayons conformes à la référence");
        }
    }
}
