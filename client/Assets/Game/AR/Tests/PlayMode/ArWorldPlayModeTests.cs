using System.Collections;
using System.Collections.Generic;
using Game.AR.Occupancy;
using Game.AR.World;
using Game.Core.Contracts;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Vec3 = System.Numerics.Vector3;

namespace Game.AR.Tests
{
    /// <summary>
    /// Critère de M2 « un robot derrière un mur n'est ni visible ni touchable », côté géométrie.
    /// <para>ÉCRIT SANS ÉDITEUR, JAMAIS EXÉCUTÉ. Ce n'est pas encore le test de rendu en XR
    /// Simulation : il lui faudrait un environnement de simulation contenant un mur (un prefab
    /// portant <c>SimulationEnvironment</c>, à créer dans l'éditeur ou à importer avec sa ligne
    /// de licence), le choisir comme environnement actif, piloter la caméra simulée, afficher un
    /// robot (lot <c>presentation</c>) et relire les pixels. Ici le mur est posé directement
    /// dans la grille d'occupation, et le test vérifie ce que la simulation interroge : ligne de
    /// vue coupée, tir arrêté par le mur.</para>
    /// </summary>
    public sealed class ArWorldPlayModeTests
    {
        const float Floor = -1.3f;
        const float Voxel = 0.1f;

        /// <summary>Remplit les voxels d'une boîte dont les bornes sont des multiples de 10 cm,
        /// repère de la session.</summary>
        static void Fill(OccupancyGrid grid, Vec3 min, Vec3 max)
        {
            for (float y = min.Y + (Voxel / 2f); y < max.Y; y += Voxel)
            {
                for (float z = min.Z + (Voxel / 2f); z < max.Z; z += Voxel)
                {
                    for (float x = min.X + (Voxel / 2f); x < max.X; x += Voxel)
                    {
                        var position = new Vec3(x, y, z);
                        grid.MarkHit(position);
                        grid.MarkHit(position);
                        grid.MarkHit(position);
                    }
                }
            }

            grid.Commit(Vec3.Zero);
            grid.Publish();
        }

        static Vec3 SessionPosition(Transform transform)
        {
            Vector3 p = transform.position;
            return new Vec3(p.x, p.y, p.z);
        }

        [UnityTest]
        public IEnumerator RobotBehindAWallIsNeitherInSightNorHittable()
        {
            // Session dont le sol est à -1,3 m. Mur de 2 m de haut et 3 m de large à 2 m devant
            // le joueur ; le robot est 1 m derrière le mur.
            var player = new GameObject("Joueur");
            player.transform.position = new Vector3(0.05f, 0.25f, 0.05f);
            var robot = new GameObject("Robot");
            robot.transform.position = new Vector3(0.05f, Floor, 3.05f);
            var grid = new OccupancyGrid();
            Fill(grid, new Vec3(-1.5f, Floor, 2f), new Vec3(1.5f, Floor + 2f, 2.2f));
            var world = new ArWorldGeometry(grid.Snapshot);
            world.SetPlayer(SessionPosition(player.transform));
            world.Rebuild(new[] { HorizontalPlane.FromBounds(Floor, -4f, -4f, 4f, 4f) });
            yield return null;

            IWorldGeometry geometry = world;
            Vec3 camera = world.Frame.ToGame(SessionPosition(player.transform));
            Vec3 feet = world.Frame.ToGame(SessionPosition(robot.transform));
            Assert.AreEqual(0f, feet.Y, 1e-5f, "le robot est posé sur le sol du jeu");
            Assert.AreEqual(1.55f, camera.Y, 1e-5f);
            Vec3 muzzle = feet + new Vec3(0f, 1.2f, 0f);

            // Ni visible : aucune ligne dégagée entre le canon et la caméra, dans les deux sens.
            Assert.IsFalse(geometry.IsLineClear(muzzle, camera));
            Assert.IsFalse(geometry.IsLineClear(camera, muzzle));

            // Ni touchable : le tir du joueur s'arrête sur le mur, 1 m avant le robot.
            Vec3 aim = Vec3.Normalize(muzzle - camera);
            Assert.IsTrue(geometry.Raycast(camera, aim, 50f, out GeometryHit hit));
            Assert.AreEqual(2f, hit.Point.Z, 0.11f);
            Assert.Less(hit.Distance, Vec3.Distance(camera, muzzle) - 0.8f);

            // Le robot qui sort du mur par le côté redevient visible et touchable.
            Vec3 beside = muzzle + new Vec3(2.5f, 0f, 0f);
            Assert.IsTrue(geometry.IsLineClear(beside, camera));
            Assert.IsFalse(geometry.Raycast(camera, Vec3.Normalize(beside - camera), Vec3.Distance(camera, beside), out _));

            // Et le mur est une couverture pour lui.
            var cover = new List<Vec3>();
            Assert.Greater(geometry.FindCoverPoints(new CoverQuery(feet, 2f, camera, 1f, 8), cover), 0);
            Assert.Greater(cover[0].Z, 2.2f);

            Object.Destroy(player);
            Object.Destroy(robot);
        }

        [UnityTest]
        public IEnumerator WorldOfTheRigRunsAndStopsWithoutError()
        {
            // Avec ou sans fournisseur AR : quelques images, puis la destruction attend la tâche
            // en cours et se désabonne des gestionnaires. Toute erreur journalisée fait échouer le test.
            ArRig rig = ArRig.Create();
            for (int frame = 0; frame < 5; frame++)
            {
                yield return null;
            }

            Assert.IsNotNull(rig.World.Geometry);
            Assert.IsNotNull(rig.World.PlayerPose);
            Assert.AreEqual(0.2f, rig.World.Geometry.NavCellSize);
            Object.Destroy(rig.Session.gameObject);
            Object.Destroy(rig.Origin.gameObject);
            yield return null;
            LogAssert.NoUnexpectedReceived();
        }
    }
}
