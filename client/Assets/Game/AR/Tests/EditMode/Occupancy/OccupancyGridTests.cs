using System;
using System.Numerics;
using Game.AR.Occupancy;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>Compteurs, blocs et suppression de la grille d'écriture. Sans Unity : ces tests
    /// tournent aussi sous <c>dotnet test</c>.</summary>
    public sealed class OccupancyGridTests
    {
        static readonly Vector3 Here = new Vector3(0.25f, 1.25f, 0.35f);

        [Test]
        public void SettingsAreCopiedAtConstruction()
        {
            var settings = new OccupancySettings { CounterMax = 2, FullThreshold = 1 };
            var grid = new OccupancyGrid(settings);
            settings.CounterMax = 8;
            Hit(grid, Here, 5);
            Assert.AreEqual(2, grid.GetCount(Here));
        }

        [Test]
        public void CounterGoesUpByOnePerMeasureAndIsCappedAtEight()
        {
            var grid = new OccupancyGrid();
            for (int measure = 1; measure <= 12; measure++)
            {
                Hit(grid, Here, 1);
                Assert.AreEqual(Math.Min(measure, 8), grid.GetCount(Here));
            }
        }

        [Test]
        public void MeasuresOfOneImageAddUp()
        {
            var grid = new OccupancyGrid();
            grid.MarkHit(Here);
            grid.MarkHit(Here + new Vector3(0.01f, 0.02f, 0.03f));
            Assert.AreEqual(0, grid.GetCount(Here), "les mesures ne comptent qu'au Commit");
            grid.Commit(Vector3.Zero);
            Assert.AreEqual(2, grid.GetCount(Here));

            for (int n = 0; n < 20; n++)
            {
                grid.MarkHit(Here);
            }

            grid.Commit(Vector3.Zero);
            Assert.AreEqual(8, grid.GetCount(Here), "plafond");
        }

        [Test]
        public void ResetToSnapshotDropsEverythingNotPublished()
        {
            var grid = new OccupancyGrid();
            Vector3 far = Here + new Vector3(3.2f, 0f, 0f);
            Vector3 gone = Here + new Vector3(0f, 0f, 2.4f);
            Hit(grid, Here, 5);
            Hit(grid, gone, 4);
            Assert.IsTrue(grid.Publish());
            int version = grid.Snapshot.Version;

            // Image terminée mais non publiée, puis image en cours : un échec au milieu de
            // Commit laisserait une partie de ces changements appliquée.
            Hit(grid, Here, 2);
            for (int n = 0; n < 5; n++)
            {
                grid.MarkFree(gone);
                grid.Commit(Vector3.Zero);
            }

            Assert.AreEqual(0, grid.GetCount(gone));
            grid.MarkHit(far);
            grid.MarkFree(Here);

            grid.ResetToSnapshot();
            Assert.AreEqual(5, grid.GetCount(Here));
            Assert.AreEqual(4, grid.GetCount(gone), "bloc vidé puis supprimé : rendu");
            Assert.AreEqual(0, grid.GetCount(far));
            Assert.AreEqual(grid.Snapshot.BlockCount, grid.BlockCount);
            Assert.IsFalse(grid.Publish(), "rien à publier : l'instantané n'a jamais vu l'état intermédiaire");
            Assert.AreEqual(version, grid.Snapshot.Version);

            // Les mesures jetées ne comptent pas ; l'image suivante s'intègre normalement, y
            // compris la suppression d'un bloc qui redevient vide.
            grid.Commit(Vector3.Zero);
            Assert.AreEqual(5, grid.GetCount(Here));
            for (int n = 0; n < 4; n++)
            {
                grid.MarkFree(gone);
                grid.Commit(Vector3.Zero);
            }

            Hit(grid, far, 3);
            Assert.IsTrue(grid.Publish());
            Assert.IsFalse(grid.Snapshot.IsOccupied(gone));
            Assert.IsTrue(grid.Snapshot.IsOccupied(far));
            Assert.IsTrue(grid.Snapshot.IsOccupied(Here));
            Assert.AreEqual(2, grid.BlockCount);
        }

        [Test]
        public void AVoxelSetAfterResetToSnapshotIsPublished()
        {
            // Niveau C : une tâche écrit un voxel puis échoue ; la grille repart de l'instantané
            // et la tâche suivante écrit dans le même bloc. Ce bloc doit être publié.
            var grid = new OccupancyGrid();
            Vector3 next = Here + new Vector3(0.1f, 0f, 0f);
            Assert.IsTrue(grid.SetFull(Here, true));
            Assert.IsTrue(grid.Publish());
            Assert.IsTrue(grid.SetFull(next, true), "même bloc que le voxel publié");

            grid.ResetToSnapshot();
            Assert.IsFalse(grid.Snapshot.IsOccupied(next));
            Assert.IsTrue(grid.SetFull(next, true));
            Assert.IsTrue(grid.Publish(), "le bloc changé après la remise à l'instantané est publié");
            Assert.IsTrue(grid.Snapshot.IsOccupied(Here));
            Assert.IsTrue(grid.Snapshot.IsOccupied(next));
        }

        [Test]
        public void DiscardedImageLeavesCountsSnapshotAndBlocksAsTheyWere()
        {
            var grid = new OccupancyGrid();
            Hit(grid, Here, 5);
            grid.Publish();
            int version = grid.Snapshot.Version;
            int blocks = grid.BlockCount;

            // Image interrompue : des mesures en attente sur un voxel connu et dans un bloc neuf.
            Vector3 far = new Vector3(5.25f, 1.25f, 5.35f);
            grid.MarkFree(Here);
            grid.MarkFree(Here);
            grid.MarkHit(far);
            Assert.AreEqual(blocks + 1, grid.BlockCount);
            grid.DiscardPending();

            Assert.AreEqual(blocks, grid.BlockCount, "le bloc neuf est rendu");
            Assert.IsFalse(grid.Publish(), "rien à publier");
            Assert.AreEqual(version, grid.Snapshot.Version);
            grid.Commit(Vector3.Zero);
            Assert.AreEqual(5, grid.GetCount(Here), "les traversées jetées ne comptent pas au Commit suivant");
            Assert.AreEqual(0, grid.GetCount(far));

            // L'image suivante s'intègre normalement.
            Hit(grid, far, 3);
            Assert.AreEqual(3, grid.GetCount(far));
            Assert.IsTrue(grid.Publish());
            Assert.IsTrue(grid.Snapshot.IsOccupied(far));
        }

        [Test]
        public void CounterGoesDownByOnePerRayWithFloorZero()
        {
            var grid = new OccupancyGrid();
            Vector3 neighbour = Here + new Vector3(0.1f, 0f, 0f);
            Hit(grid, Here, 5);
            Hit(grid, neighbour, 8);
            for (int ray = 1; ray <= 7; ray++)
            {
                grid.MarkFree(Here);
                grid.Commit(Vector3.Zero);
                Assert.AreEqual(Math.Max(5 - ray, 0), grid.GetCount(Here));
            }

            Assert.AreEqual(8, grid.GetCount(neighbour));
            grid.MarkFree(neighbour);
            grid.MarkFree(neighbour);
            grid.MarkFree(neighbour);
            grid.Commit(Vector3.Zero);
            Assert.AreEqual(5, grid.GetCount(neighbour), "trois rayons dans la même image");
        }

        [Test]
        public void MeasuresOfOneImageAreSummedWhateverTheirOrder()
        {
            // Lecture littérale. Compteur au plafond, puis dans une même image cinq « touché » et
            // cinq « traversé ». Appliqués un par un, ils donneraient 3 ou 8 selon l'ordre ; la
            // somme (0) laisse 8. Les autres règles sont dans OccupancyRuleTests.
            var first = new OccupancyGrid(new OccupancySettings { Rule = IntegrationRule.Literal });
            var second = new OccupancyGrid(new OccupancySettings { Rule = IntegrationRule.Literal });
            Hit(first, Here, 8);
            Hit(second, Here, 8);
            for (int n = 0; n < 5; n++)
            {
                first.MarkHit(Here);
                second.MarkFree(Here);
            }

            for (int n = 0; n < 5; n++)
            {
                first.MarkFree(Here);
                second.MarkHit(Here);
            }

            first.Commit(Vector3.Zero);
            second.Commit(Vector3.Zero);
            Assert.AreEqual(8, first.GetCount(Here));
            Assert.AreEqual(8, second.GetCount(Here));

            // Deux « traversé » et un « touché » : -1 au total.
            first.MarkFree(Here);
            first.MarkHit(Here);
            first.MarkFree(Here);
            first.Commit(Vector3.Zero);
            Assert.AreEqual(7, first.GetCount(Here));
        }

        [Test]
        public void TensOfThousandsOfMeasuresOnOneVoxelDoNotOverflow()
        {
            // Touchés et traversées sont comptés à part, chacun plafonné : 70 000 traversées ne
            // débordent pas sur le compte des touchés (le voxel passerait alors pour touché).
            var grid = new OccupancyGrid(new OccupancySettings { CounterMax = 255 });
            for (int n = 0; n < 70000; n++)
            {
                grid.MarkHit(Here);
            }

            grid.Commit(Vector3.Zero);
            Assert.AreEqual(255, grid.GetCount(Here));
            for (int n = 0; n < 70000; n++)
            {
                grid.MarkFree(Here);
            }

            grid.Commit(Vector3.Zero);
            Assert.AreEqual(0, grid.GetCount(Here));
        }

        [Test]
        public void FreeingEmptySpaceAllocatesNothing()
        {
            var grid = new OccupancyGrid();
            grid.MarkFree(Here);
            grid.Commit(Vector3.Zero);
            Assert.AreEqual(0, grid.BlockCount);
            Assert.AreEqual(0, grid.GetCount(Here));
        }

        [Test]
        public void BlockEmptiedByFreeingIsRemoved()
        {
            var grid = new OccupancyGrid();
            Hit(grid, Here, 1);
            Assert.AreEqual(1, grid.BlockCount);
            grid.MarkFree(Here);
            grid.Commit(Vector3.Zero);
            Assert.AreEqual(0, grid.BlockCount);
            Hit(grid, Here, 1);
            Assert.AreEqual(1, grid.GetCount(Here), "un bloc recyclé repart de zéro");
        }

        [Test]
        public void NegativeCoordinatesRoundDown()
        {
            var grid = new OccupancyGrid();
            Hit(grid, new Vector3(-0.05f, -0.05f, -0.05f), 1);
            Assert.AreEqual(1, grid.GetCount(new Vector3(-0.01f, -0.09f, -0.05f)));
            Assert.AreEqual(0, grid.GetCount(new Vector3(0.01f, -0.05f, -0.05f)), "le voxel 0 n'est pas le voxel -1");
            Assert.AreEqual(0, grid.GetCount(new Vector3(-0.11f, -0.05f, -0.05f)));

            // De part et d'autre d'une limite de bloc négative (-1,6 m) : deux blocs distincts.
            Hit(grid, new Vector3(-1.65f, 0.05f, 0.05f), 1);
            Hit(grid, new Vector3(-1.55f, 0.05f, 0.05f), 1);
            Assert.AreEqual(1, grid.GetCount(new Vector3(-1.65f, 0.05f, 0.05f)));
            Assert.AreEqual(1, grid.GetCount(new Vector3(-1.55f, 0.05f, 0.05f)));
            Assert.AreEqual(3, grid.BlockCount);
        }

        [Test]
        public void BlocksFartherThanFifteenMetresFromThePlayerAreRemoved()
        {
            var grid = new OccupancyGrid();
            Vector3 near = new Vector3(0.85f, 0.85f, 0.85f);
            Vector3 far = new Vector3(20.05f, 0.85f, 0.85f);
            grid.MarkHit(near);
            grid.MarkHit(far);
            grid.Commit(new Vector3(10f, 0f, 0f));
            Assert.AreEqual(1, grid.GetCount(near));
            Assert.AreEqual(1, grid.GetCount(far));

            // Le joueur avance : le premier bloc (centre en x = 0,8) passe à plus de 15 m.
            grid.Commit(new Vector3(16.5f, 0.8f, 0.8f));
            Assert.AreEqual(0, grid.GetCount(near));
            Assert.AreEqual(1, grid.GetCount(far));
            Assert.AreEqual(1, grid.BlockCount);

            // Juste en deçà du rayon, le bloc reste.
            grid.Commit(new Vector3(20f + 14.9f, 0.8f, 0.8f));
            Assert.AreEqual(1, grid.BlockCount);
        }

        [Test]
        public void NonFinitePositionsAreIgnored()
        {
            var grid = new OccupancyGrid();
            Hit(grid, Here, 1);
            grid.MarkHit(new Vector3(float.NaN, 0f, 0f));
            grid.MarkHit(new Vector3(0f, float.PositiveInfinity, 0f));
            grid.MarkFree(new Vector3(0f, 0f, 1e12f));
            grid.Commit(new Vector3(float.NaN, 0f, 0f));
            Assert.AreEqual(1, grid.BlockCount, "une position de joueur non finie ne supprime rien");
            Assert.AreEqual(0, grid.GetCount(new Vector3(float.NaN, 0f, 0f)));
        }

        static void Hit(OccupancyGrid grid, Vector3 position, int images)
        {
            for (int n = 0; n < images; n++)
            {
                grid.MarkHit(position);
                grid.Commit(Vector3.Zero);
            }
        }
    }
}
