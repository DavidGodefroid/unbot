using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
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
    /// <para>Les passants sont joués sur cinq phases (départ décalé de 0 à 8 cm) : sur une
    /// seule, le résultat dépend de la position des faces par rapport aux limites de voxel.</para>
    /// </summary>
    public sealed class OccupancyMotionTests
    {
        const int Columns = 80;
        const int Rows = 60;
        const float Focal = 66.25f;
        const float Noise = 0.005f;
        const float Voxel = 0.1f;
        const float WalkingSpeed = 1.4f;
        const int Phases = 5;
        const float PhaseStep = 0.02f;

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

        void Restart(IntegrationRule rule)
        {
            _world = new FakeWorldGeometry(-8f, -3f, 8f, 10f);
            _grid = new OccupancyGrid(new OccupancySettings { Rule = rule });
            _noiseState = 20261201u;
        }

        DepthFrame Render(Pose pose)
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

            return new DepthFrame(depth, null, Columns, Rows, Focal, Focal, Columns / 2f, Rows / 2f, pose);
        }

        void See(Pose pose)
        {
            _grid.Integrate(Render(pose));
            _grid.Publish();
        }

        int AddPasserBy(float centerX, float frontZ)
        {
            return _world.AddBox(
                new Vector3(centerX - (PasserBy.X / 2f), 0f, frontZ),
                new Vector3(centerX + (PasserBy.X / 2f), PasserBy.Y, frontZ + PasserBy.Z));
        }

        /// <summary>Passant qui avance vers la caméra de 5,5 m (plus <paramref name="phase"/>) à
        /// 1,2 m : nombre d'images où la grille coupe la ligne (la référence la coupe à chaque
        /// image), puis nombre d'images pour que la ligne se dégage une fois le passant parti.</summary>
        void Approach(IntegrationRule rule, float hertz, float phase, out int cut, out int images, out int imagesToClear)
        {
            Restart(rule);
            Pose camera = LookingFrom(new Vector3(0f, 1.5f, 0f), 0f);
            var eye = new Vector3(0.05f, 1.25f, 0.05f);
            var behind = new Vector3(0.05f, 1.25f, 7.05f);
            _world.AddBox(new Vector3(-6f, 0f, 7.5f), new Vector3(6f, 3f, 7.7f));
            See(camera);
            Assert.IsTrue(_grid.Snapshot.IsLineClear(eye, behind), "ligne dégagée avant le passant");

            float start = 5.5f + phase;
            const float End = 1.2f;
            images = (int)((start - End) / WalkingSpeed * hertz) + 1;
            cut = 0;
            int box = 0;
            for (int n = 0; n < images; n++)
            {
                box = AddPasserBy(0f, start - (n * WalkingSpeed / hertz));
                Assert.IsFalse(_world.IsLineClear(eye, behind), "référence");
                See(camera);
                cut += _grid.Snapshot.IsLineClear(eye, behind) ? 0 : 1;
                if (n < images - 1)
                {
                    _world.RemoveBox(box);
                }
            }

            _world.RemoveBox(box);
            imagesToClear = 0;
            while (!_grid.Snapshot.IsLineClear(eye, behind) && imagesToClear < 30)
            {
                See(camera);
                imagesToClear++;
            }
        }

        // Mesuré sur cinq phases, part des images coupées (moyenne, pire phase) et images pour
        // dégager la ligne après son départ (pire phase) :
        //   15 Hz : 0,826, 0,723, 2 images ; à la lettre 0,821, 0,723, 2 images
        //   30 Hz : 0,985, 0,978, 3 images
        //   60 Hz : 0,994, 0,989, 6 images (0,1 s)
        // Sur la seule phase 0, testée avant, la lecture littérale donnait 46 images coupées sur
        // 47 à 15 Hz et 3 images pour dégager à 60 Hz : un départ à 5,50 m pile pose la face du
        // passant sur une limite de voxel, ce qui double ses chances de remplir un voxel.
        // Tant que le passant est à plus de 4 m environ, un voxel de sa face reçoit moins de
        // trois mesures par image : à 15 Hz, où la face change de voxel à chaque image, la
        // ligne n'est coupée qu'une fois le passant plus près, plus ou moins tôt selon la
        // phase. La règle d'intégration n'y change rien : l'obstacle est vu de face.
        [TestCase(IntegrationRule.SurfaceAware, 15f, 0.78f, 0.70f, 3)]
        [TestCase(IntegrationRule.Literal, 15f, 0.78f, 0.70f, 3)]
        [TestCase(IntegrationRule.SurfaceAware, 30f, 0.97f, 0.96f, 4)]
        [TestCase(IntegrationRule.SurfaceAware, 60f, 0.98f, 0.97f, 7)]
        public void PasserByWalkingTowardsTheCameraCutsTheLineBehindThem(
            IntegrationRule rule, float hertz, float minShare, float minWorstShare, int maxImagesToClear)
        {
            int cut = 0;
            int images = 0;
            int slowest = 0;
            float worst = 1f;
            for (int phase = 0; phase < Phases; phase++)
            {
                Approach(rule, hertz, phase * PhaseStep, out int cutNow, out int imagesNow, out int imagesToClear);
                cut += cutNow;
                images += imagesNow;
                slowest = Math.Max(slowest, imagesToClear);
                worst = MathF.Min(worst, (float)cutNow / imagesNow);
            }

            Console.WriteLine($"passant de face, {rule}, {hertz} Hz : coupée {cut}/{images} = {(float)cut / images:P1}, pire phase {worst:P1}, dégagée en {slowest} image(s) au plus");
            Assert.That((float)cut / images, Is.GreaterThanOrEqualTo(minShare), "part des images où la ligne est coupée");
            Assert.That(worst, Is.GreaterThanOrEqualTo(minWorstShare), "pire phase");
            Assert.That(slowest, Is.LessThanOrEqualTo(maxImagesToClear), "images pour dégager la ligne après son départ");
        }

        /// <summary>Caisse de 60 cm posée à <paramref name="distance"/> devant un mur à 7 m, vue
        /// huit images par une caméra immobile à 1 m du sol, puis retirée : nombre d'images
        /// jusqu'à ce qu'aucun voxel de la caisse ne soit plein.</summary>
        int ImagesToEmptyARemovedCrate(IntegrationRule rule, float distance)
        {
            Restart(rule);
            _world.AddBox(new Vector3(-3f, 0f, 7f), new Vector3(3f, 2.5f, 7.2f));
            Pose camera = LookingFrom(new Vector3(0.03f, 1f, 0.07f), 0f);
            int crate = _world.AddBox(new Vector3(-0.3f, 0f, distance), new Vector3(0.3f, 0.6f, distance + 0.6f));
            for (int n = 0; n < 8; n++)
            {
                See(camera);
            }

            Assert.IsTrue(CrateHasAFullVoxel(distance), "caisse vue");
            Assert.IsTrue(_world.RemoveBox(crate));
            int images = 0;
            while (CrateHasAFullVoxel(distance) && images < 30)
            {
                See(camera);
                images++;
            }

            return images;
        }

        bool CrateHasAFullVoxel(float distance)
        {
            for (float y = 0.15f; y < 0.6f; y += Voxel)
            {
                for (float z = distance - Voxel; z < distance + 0.6f; z += Voxel)
                {
                    for (float x = -0.35f; x < 0.35f; x += Voxel)
                    {
                        if (_grid.Snapshot.IsOccupied(new Vector3(x, y, z)))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        // Mesuré, images pour vider la caisse retirée : 3 à 3 m, 6 à 5 m, pour les deux règles.
        // Avec une marge d'arrêt de 15 cm comptée depuis le plan de la surface, la règle par
        // défaut ne vidait jamais, à 5 m, un voxel du bas de la caisse (10 à 20 cm du sol) :
        // seuls les rayons qui touchent le sol derrière elle le traversent, et ils s'arrêtaient
        // à 15 cm du sol.
        [TestCase(IntegrationRule.SurfaceAware, 3f, 3)]
        [TestCase(IntegrationRule.Literal, 3f, 3)]
        [TestCase(IntegrationRule.SurfaceAware, 5f, 6)]
        [TestCase(IntegrationRule.Literal, 5f, 6)]
        public void RemovedCrateIsEmptiedWithinAFewImages(IntegrationRule rule, float distance, int maxImages)
        {
            int images = ImagesToEmptyARemovedCrate(rule, distance);
            Console.WriteLine($"caisse retirée, {rule}, {distance} m : vidée en {images} image(s)");
            Assert.LessOrEqual(images, maxImages);
        }

        // Ancien cas, gardé pour la lecture littérale : sur la seule phase 0 (face du passant
        // posée sur une limite de voxel au départ), 46 images coupées sur 47 à 15 Hz.
        [Test]
        public void LiteralRuleCutsTheLineOfAPasserByStartingOnAVoxelBoundary()
        {
            Approach(IntegrationRule.Literal, 15f, 0f, out int cut, out int images, out int imagesToClear);

            Console.WriteLine($"passant de face, Literal, phase 0, 15 Hz : coupée {cut}/{images}, dégagée en {imagesToClear} image(s)");
            Assert.That((float)cut / images, Is.GreaterThanOrEqualTo(0.95f), "part des images où la ligne est coupée");
            Assert.That(imagesToClear, Is.LessThanOrEqualTo(3), "images pour dégager la ligne après son départ");
        }

        // Mesuré sur cinq phases, coupée quand il est sur la ligne / coupée à tort le reste du
        // temps (juste après son passage) :
        //   15 Hz : 27 sur 27, 4,3 % (8 images sur 188) ; à la lettre 26 sur 27, 3,2 %
        //   30 Hz : 53 sur 54, 2,4 %
        //   60 Hz : 107 sur 107, 1,7 %
        // Un voxel touché n'étant plus vidé dans la même image, le bord arrière du passant
        // tient une image de plus qu'à la lettre : la ligne est coupée plus sûrement quand il
        // est dessus, et un peu plus souvent juste après.
        [TestCase(IntegrationRule.SurfaceAware, 15f, 0.97f)]
        [TestCase(IntegrationRule.Literal, 15f, 0.95f)]
        [TestCase(IntegrationRule.SurfaceAware, 30f, 0.97f)]
        [TestCase(IntegrationRule.SurfaceAware, 60f, 0.97f)]
        public void PasserByCrossingSidewaysCutsTheLineOnlyWhileInTheWay(IntegrationRule rule, float hertz, float minCutWhenBlocked)
        {
            int blocked = 0;
            int cutWhenBlocked = 0;
            int clear = 0;
            int cutWhenClear = 0;
            for (int phase = 0; phase < Phases; phase++)
            {
                Restart(rule);
                Pose camera = LookingFrom(new Vector3(0f, 1.5f, 0f), 0f);
                var eye = new Vector3(0.05f, 1.25f, 0.05f);
                var behind = new Vector3(0.05f, 1.25f, 7.05f);
                _world.AddBox(new Vector3(-6f, 0f, 7.5f), new Vector3(6f, 3f, 7.7f));
                See(camera);

                float start = -2f + (phase * PhaseStep);
                const float End = 2f;
                int images = (int)((End - start) / WalkingSpeed * hertz) + 1;
                for (int n = 0; n < images; n++)
                {
                    int box = AddPasserBy(start + (n * WalkingSpeed / hertz), 3f + (phase * PhaseStep));
                    bool reference = !_world.IsLineClear(eye, behind);
                    See(camera);
                    bool cut = !_grid.Snapshot.IsLineClear(eye, behind);
                    blocked += reference ? 1 : 0;
                    cutWhenBlocked += reference && cut ? 1 : 0;
                    clear += reference ? 0 : 1;
                    cutWhenClear += !reference && cut ? 1 : 0;
                    _world.RemoveBox(box);
                }
            }

            Console.WriteLine($"passant latéral, {rule}, {hertz} Hz : coupée à raison {cutWhenBlocked}/{blocked}, à tort {cutWhenClear}/{clear} = {(float)cutWhenClear / clear:P1}");
            Assert.That(blocked, Is.GreaterThan(3 * Phases), "le passant doit rester assez d'images sur la ligne");
            Assert.That((float)cutWhenBlocked / blocked, Is.GreaterThanOrEqualTo(minCutWhenBlocked), "ligne coupée quand il est dessus");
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

            // Mesuré : 1,00 jusqu'à 45° d'incidence (x de -0,95 à 0), 1,00 de 45° à 65° (x de 0 à
            // 1,7), 0,565 de 65° à 75° (à la lettre : 1,00, 0,994 et 0,40). Au-delà de 65°, la
            // caméra immobile ne mesure qu'un voxel sur deux le long du mur (deux colonnes
            // d'échantillons voisines y sont à 19 cm l'une de l'autre) : 0,565 est la part des
            // voxels mesurés, elle ne monte pas avec plus d'images. Plus aucun n'est vidé.
            float nearShare = FullShareOfWall(-0.95f, 0f);
            float middleShare = FullShareOfWall(0.05f, 1.7f);
            float grazingShare = FullShareOfWall(1.75f, 4f);
            Console.WriteLine($"mur en biais : {nearShare:F3} de 19° à 45°, {middleShare:F3} de 45° à 65°, {grazingShare:F3} de 65° à 75°");
            Assert.That(nearShare, Is.GreaterThanOrEqualTo(0.98f), "incidence de 19° à 45°");
            Assert.That(middleShare, Is.GreaterThanOrEqualTo(0.98f), "incidence de 45° à 65°");
            Assert.That(grazingShare, Is.GreaterThanOrEqualTo(0.5f), "incidence de 65° à 75°");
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

        [Test]
        public void IndicativeIntegrationTime()
        {
            // Durée indicative, affichée et non vérifiée : elle dépend de la machine. Pire cas
            // connu : mur de face à 7,5 m plus le sol, chaque rayon traverse 60 à 75 voxels.
            // Le meilleur de douze tours de vingt images : les premiers laissent le code se
            // compiler puis s'optimiser.
            Pose camera = LookingFrom(new Vector3(0f, 1.5f, 0f), 0f);
            foreach (IntegrationRule rule in new[] { IntegrationRule.Literal, IntegrationRule.SurfaceAware })
            {
                Restart(rule);
                _world.AddBox(new Vector3(-6f, 0f, 7.5f), new Vector3(6f, 3f, 7.7f));
                DepthFrame frame = Render(camera);
                double best = double.MaxValue;
                for (int pass = 0; pass < 12; pass++)
                {
                    Thread.Sleep(pass < 4 ? 150 : 0);
                    var watch = Stopwatch.StartNew();
                    for (int n = 0; n < 20; n++)
                    {
                        _grid.Integrate(frame);
                    }

                    best = Math.Min(best, watch.Elapsed.TotalMilliseconds / 20);
                }

                Console.WriteLine($"intégration d'une image, {rule} : {best:F2} ms");
                _grid.Publish();
                Assert.IsFalse(_grid.Snapshot.IsLineClear(new Vector3(0.05f, 1.25f, 7f), new Vector3(0.05f, 1.25f, 8.2f)), "le mur");
            }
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
