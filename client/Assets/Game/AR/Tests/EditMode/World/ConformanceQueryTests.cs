using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.World;
using Game.Core.Contracts;
using Game.Core.Testing;
using NUnit.Framework;

namespace Game.AR.Tests
{
    /// <summary>
    /// Conformité croisée, requêtes : rayons, lignes de vue, points de couverture et
    /// d'apparition d'<see cref="ArWorldGeometry"/> comparés à <see cref="FakeWorldGeometry"/>
    /// sur les pièces scannées. Tirages semés ; seuils fixés un peu sous les valeurs mesurées,
    /// rappelées à côté de chaque cas.
    /// </summary>
    public sealed class ConformanceQueryTests
    {
        const float Voxel = 0.1f;

        // Mesuré sur 1 500 rayons (touché ou manqué des deux côtés / à 15 cm près parmi les
        // touchés / pas plus loin que la référence à un voxel près) : voir les cas. Un rayon
        // rasant entre dans le voxel plein bien avant d'atteindre la surface : il touche plus
        // tôt, jamais plus tard. Les rayons qui touchent plus tard ou manquent passent par un
        // trou : une face jamais vue ou trop peu mesurée (dessus d'une voiture vu de loin).
        // Salon 100 / 98,0 / 98,8 % et 99,6 / 94,1 / 99,3 % ; couloir 100 / 100 / 100 % et
        // 99,8 / 90,2 / 100 % ; rue 99,1 / 98,6 / 98,6 % et 98,9 / 97,2 / 98,9 %.
        // À la lettre (IntegrationRule.Literal), le couloir décalé donnait 76,7 / 93,4 / 99,9 % :
        // les vues rasantes vidaient le mur de gauche, qui ne mord que de 3 cm sur ses voxels.
        // Les rayons qui le traversaient le touchent maintenant, en incidence rasante pour la
        // plupart, donc plus de 15 cm avant la face : d'où 90,2 % « à 15 cm » au lieu de 93,4 %.
        [TestCase(ConformanceRoom.Living, false, 0.99, 0.96, 0.97)]
        [TestCase(ConformanceRoom.Living, true, 0.98, 0.92, 0.98)]
        [TestCase(ConformanceRoom.Corridor, false, 0.99, 0.98, 0.99)]
        [TestCase(ConformanceRoom.Corridor, true, 0.99, 0.88, 0.99)]
        [TestCase(ConformanceRoom.Street, false, 0.98, 0.96, 0.97)]
        [TestCase(ConformanceRoom.Street, true, 0.97, 0.95, 0.97)]
        public void RaycastsAgreeWithinOneVoxel(string name, bool shifted, double minSameOutcome, double minClose, double minNotLater)
        {
            ConformanceRoom room = ConformanceRoom.Get(name, shifted);
            uint seed = 20261201u;
            int rays = 0;
            int sameOutcome = 0;
            int bothHit = 0;
            int close = 0;
            int notLater = 0;
            int nearSurface = 0;
            while (rays < 1500)
            {
                Vector3 origin = room.RandomPoint(ref seed, 0.4f, 1.8f);
                float yaw = ConformanceRoom.Next(ref seed) * 2f * MathF.PI;
                float pitch = (ConformanceRoom.Next(ref seed) - 0.6f) * 1f;
                if (room.Fake.IsOccupied(origin) || room.TouchesAnObstacle(origin))
                {
                    continue;
                }

                var direction = new Vector3(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch), MathF.Cos(pitch) * MathF.Cos(yaw));
                bool expected = room.Fake.Raycast(origin, direction, 10f, out GeometryHit reference);
                bool actual = room.World.Raycast(origin, direction, 10f, out GeometryHit hit);
                rays++;
                sameOutcome += expected == actual ? 1 : 0;
                if (actual)
                {
                    Assert.AreEqual(0f, Vector3.Distance(hit.Point, origin + (direction * hit.Distance)), 1e-3f, "point et distance cohérents");
                }

                if (expected && actual)
                {
                    bothHit++;
                    close += MathF.Abs(hit.Distance - reference.Distance) <= 1.5f * Voxel ? 1 : 0;
                    notLater += hit.Distance <= reference.Distance + Voxel + 0.01f ? 1 : 0;
                    nearSurface += IsNearSurface(room.Fake, hit.Point) ? 1 : 0;
                }
            }

            double outcome = (double)sameOutcome / rays;
            double closeRate = (double)close / bothHit;
            double notLaterRate = (double)notLater / bothHit;
            double nearRate = (double)nearSurface / bothHit;
            Console.WriteLine($"{name} décalé={shifted} : même issue {outcome:P1}, à 15 cm {closeRate:P1}, pas plus tard {notLaterRate:P1}, impact à un voxel d'une surface {nearRate:P1} ({bothHit} touchés)");
            Assert.GreaterOrEqual(outcome, minSameOutcome);
            Assert.GreaterOrEqual(closeRate, minClose);
            Assert.GreaterOrEqual(notLaterRate, minNotLater);

            // « À un voxel près » : le point d'impact est à moins d'un voxel d'une vraie surface.
            Assert.GreaterOrEqual(nearRate, 0.995);
        }

        /// <summary>Vrai si le sol ou une boîte de la référence passe à un voxel au plus du point.</summary>
        static bool IsNearSurface(FakeWorldGeometry fake, Vector3 point)
        {
            if (point.Y <= Voxel + 0.01f)
            {
                return true;
            }

            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (fake.IsOccupied(point + (new Vector3(dx, dy, dz) * (Voxel + 0.001f))))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        // Mesuré sur 2 000 segments (accord / dégagés à tort) : salon 98,8 / 0,05 % et
        // 95,5 / 0,25 % ; couloir 100 / 0 % et 95,1 / 0 % ; rue 99,0 / 0,10 % et 97,9 / 0,05 %
        // (à la lettre : 97,0 / 0,05 et 96,0 / 0,45 ; 98,2 / 0 et 96,5 / 0 ; 97,3 / 0,10 et
        // 97,8 / 0,15). Les désaccords sont presque tous des lignes coupées par un voxel plein
        // qui dépasse de la face réelle (jusqu'à 7 cm en pose décalée) ou par les voxels du
        // sol. Les lignes dégagées à tort qui restent passent par une face jamais vue (l'arrière
        // de la bibliothèque) ou trop peu mesurée (le bout et le dessus d'une voiture).
        // Dans le couloir et le salon décalés, l'accord baisse de 1,4 et 0,5 point : les murs
        // et les meubles ne sont plus vidés, donc les lignes qui les frôlent à moins de 7 cm
        // sont coupées. C'est le côté sûr pour la couverture.
        [TestCase(ConformanceRoom.Living, false, 0.97, 0.002)]
        [TestCase(ConformanceRoom.Living, true, 0.94, 0.005)]
        [TestCase(ConformanceRoom.Corridor, false, 0.99, 0.001)]
        [TestCase(ConformanceRoom.Corridor, true, 0.94, 0.001)]
        [TestCase(ConformanceRoom.Street, false, 0.98, 0.002)]
        [TestCase(ConformanceRoom.Street, true, 0.96, 0.002)]
        public void LinesOfSightAgree(string name, bool shifted, double minAgreement, double maxWronglyClear)
        {
            ConformanceRoom room = ConformanceRoom.Get(name, shifted);
            uint seed = 42u;
            int lines = 0;
            int agree = 0;
            int wronglyClear = 0;
            while (lines < 2000)
            {
                Vector3 a = room.RandomPoint(ref seed, 0.3f, 1.9f);
                Vector3 b = room.RandomPoint(ref seed, 0.3f, 1.9f);
                if (room.Fake.IsOccupied(a) || room.Fake.IsOccupied(b))
                {
                    continue;
                }

                bool expected = room.Fake.IsLineClear(a, b);
                bool actual = room.World.IsLineClear(a, b);
                Assert.AreEqual(actual, room.World.IsLineClear(b, a), "symétrique");
                lines++;
                agree += expected == actual ? 1 : 0;
                wronglyClear += actual && !expected ? 1 : 0;
            }

            Console.WriteLine($"{name} décalé={shifted} : lignes en accord {(double)agree / lines:P1}, dégagées à tort {(double)wronglyClear / lines:P2}");
            Assert.GreaterOrEqual((double)agree / lines, minAgreement);
            Assert.LessOrEqual((double)wronglyClear / lines, maxWronglyClear);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CoverExistsBehindTheBookshelfOfTheLivingRoom(bool shifted)
        {
            ConformanceRoom room = ConformanceRoom.Get(ConformanceRoom.Living, shifted);
            Vector3 offset = room.Scan.Offset;
            Vector3 threat = room.Scan.Player;

            // Un robot dans le coin derrière la bibliothèque (x de -2,4 à -1,2, z de 0,8 à 1,2).
            var query = new CoverQuery(new Vector3(-1.8f, 0f, 2f) + offset, 1.5f, threat, 1f, 50);
            var expected = new List<Vector3>();
            var actual = new List<Vector3>();
            Assert.Greater(room.Fake.FindCoverPoints(in query, expected), 0, "référence");
            Assert.Greater(room.World.FindCoverPoints(in query, actual), 0);

            int confirmed = 0;
            for (int n = 0; n < actual.Count; n++)
            {
                Vector3 point = actual[n];
                Assert.IsTrue(room.World.IsWalkable(point));
                Assert.IsFalse(room.World.IsLineClear(new Vector3(point.X, 1f, point.Z), threat));
                // Voisine d'un obstacle de la référence, à une case près (pose alignée : la case
                // au contact de l'obstacle est elle-même bloquée).
                bool near = false;
                for (int k = 0; k < 9; k++)
                {
                    near |= room.TouchesAnObstacle(point + new Vector3(((k % 3) - 1) * 0.2f, 0f, ((k / 3) - 1) * 0.2f));
                }

                Assert.IsTrue(near);
                confirmed += !room.Fake.IsLineClear(new Vector3(point.X, 1f, point.Z), threat) ? 1 : 0;
            }

            // Le plus proche est bien derrière la bibliothèque, et la référence le dit caché aussi.
            Assert.Less(actual[0].X, -1.2f + offset.X);
            Assert.Greater(actual[0].Z, 1.2f + offset.Z);
            Console.WriteLine($"salon décalé={shifted} : {actual.Count} points de couverture (référence {expected.Count}), {confirmed} cachés selon la référence");
            Assert.GreaterOrEqual(confirmed, actual.Count * 0.9);

            // Debout devant la bibliothèque, à 1 m du joueur de face : aucune couverture à 30 cm.
            var open = new CoverQuery(new Vector3(0f, 0f, -1f) + offset, 0.3f, threat, 1f, 50);
            actual.Clear();
            Assert.AreEqual(0, room.World.FindCoverPoints(in open, actual));
        }

        // Mesuré, points de la requête du directeur (3 à 12 m, dégagement 0,5 m, hors de vue
        // d'abord, 256 au plus) : nombre côté AR et part valide selon la référence, dégagement
        // jugé à un voxel près. Salon 48 et 36, couloir 21 et 20, rue 256 et 256, tous
        // valides. Le scan du salon s'arrête aussi dans le coin derrière la bibliothèque, seul
        // endroit d'où se voit sa face arrière : sans cet arrêt, un point à 30 cm de cette face
        // jamais vue n'était pas valide. À la lettre, le salon aligné ne donnait que 29 points :
        // ce coin, dont l'accès fait une case de large, était fermé par un voxel de trop.
        [TestCase(ConformanceRoom.Living, false, 1.0)]
        [TestCase(ConformanceRoom.Living, true, 1.0)]
        [TestCase(ConformanceRoom.Corridor, false, 1.0)]
        [TestCase(ConformanceRoom.Corridor, true, 1.0)]
        [TestCase(ConformanceRoom.Street, false, 1.0)]
        [TestCase(ConformanceRoom.Street, true, 1.0)]
        public void SpawnPointsAreValidForTheReferenceAndInItsOrder(string name, bool shifted, double minValid)
        {
            ConformanceRoom room = ConformanceRoom.Get(name, shifted);
            Vector3 player = room.Scan.Player;
            var actual = new List<Vector3>();
            var allowed = new List<Vector3>();
            int count = room.World.FindSpawnPoints(new SpawnQuery(player, 3f, 12f, 0.5f, true, 256), actual);
            room.Fake.FindSpawnPoints(new SpawnQuery(player, 3f, 12f, 0.5f - Voxel, false, int.MaxValue), allowed);
            var valid = new HashSet<Vector3>(allowed);
            Assert.Greater(count, 0);
            int confirmed = 0;
            foreach (Vector3 point in actual)
            {
                confirmed += valid.Contains(point) ? 1 : 0;
                Assert.IsTrue(room.World.IsWalkable(point));
            }

            Console.WriteLine($"{name} décalé={shifted} : {count} points d'apparition, {confirmed} valides selon la référence");
            Assert.GreaterOrEqual((double)confirmed / count, minValid);

            // Même ordre que la référence : sans préférence de vue, les points communs aux deux
            // listes complètes se suivent dans le même ordre (distance, puis numéro de case).
            actual.Clear();
            room.World.FindSpawnPoints(new SpawnQuery(player, 3f, 12f, 0.5f - Voxel, false, int.MaxValue), actual);
            var returned = new HashSet<Vector3>(actual);
            actual.RemoveAll(point => !valid.Contains(point));
            allowed.RemoveAll(point => !returned.Contains(point));
            Assert.Greater(actual.Count, 10);
            CollectionAssert.AreEqual(allowed, actual);
        }
    }
}
