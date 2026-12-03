using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Game.Core.Contracts;
using Game.Core.Player;
using Game.Net.Match;
using Game.Net.Tests.Squad;
using NUnit.Framework;

namespace Game.App.SquadBench
{
    /// <summary>
    /// Les quatre scénarios du banc d'escouade (issue #23), joués par quatre <see cref="SquadSession"/> du
    /// produit contre un VRAI Nakama. Chaque scénario joue le premier groupe jusqu'à sa fin, puis vérifie :
    /// chaque robot placé est détruit une fois, aucun message rejeté ni variation sans base, aucun
    /// <c>MatchError</c> hors des courses admises, robots affichés au même endroit que chez l'hôte (p95), règlement en base.
    /// </summary>
    public sealed class ProductEncounterTests
    {
        private const double EncounterTimeoutSeconds = 300;

        /// <summary>
        /// Refus qui naissent de la latence et non d'une erreur du client : un message parti avant que le
        /// <c>ServerFrame</c> qui annonce un kill, une mise à terre ou un départ ne soit arrivé. Cinq chemins du
        /// serveur (<c>server/internal/squad</c>) :
        /// <c>ROBOT_DESTROYED</c> « robot déjà détruit » (<c>ShotClaim</c>, <c>shots.go</c>) et « robot détruit »
        /// (<c>RobotFireIntent</c> de l'hôte, <c>messages.go</c>) ; <c>NOT_ALIVE</c> « le tireur n'est pas en jeu »
        /// (<c>ShotClaim</c>, <c>shots.go</c>), « le joueur n'est pas en jeu » (<c>PickupClaim</c>, <c>shots.go</c>) et
        /// « cible absente ou hors jeu » (<c>RobotFireIntent</c> vers un joueur à terre ou parti, <c>messages.go</c>).
        /// Plafonnées par téléphone (<see cref="CheckRaces"/>) ; tout autre code (cadence, munitions, distance, tir
        /// inconnu, placement...) fait échouer le scénario.
        /// </summary>
        private static readonly string[] Races = { "ROBOT_DESTROYED", "NOT_ALIVE" };

        /// <summary>
        /// Écart maximal (p95, cm) entre un robot affiché par un non-hôte et le même chez l'hôte 150 ms plus tôt.
        /// Réseau seul, colocalisation parfaite ; la spec vise 10 cm de bout en bout (section 5), mesurés sur appareil.
        /// </summary>
        private const double MaxDisplayGapCm = 20;

        /// <summary>Budget réseau par client, reçu comme envoyé (spec, section 5 ; ADR 0010), charge utile seule.</summary>
        private const double MaxKbitPerSecond = 20;

        [Test]
        public void FourClientsFinishAnEncounter()
        {
            using (ProductBench bench = ProductBench.Open())
            {
                bench.Pilots[3].Expose(SquadArena.Open);
                bench.Pilots.Take(3).ToList().ForEach(p => p.HoldFire = true);
                Play(bench, 3, null, () => bench.Pilots.ForEach(p => p.HoldFire &= bench.Phones[3].Seen.Downs == 0));
                CollectionAssert.AreEqual(new[] { 0 }, bench.HostHistory, "l'hôte d'origine a tenu tout le groupe");
                Assert.Greater(bench.Phones[3].Seen.Downs, 0, "le joueur imprudent a été mis à terre\n" + bench.Describe());
                Assert.Greater(bench.Phones[3].Seen.Revives, 0, "puis relevé par un coéquipier\n" + bench.Describe());
            }
        }

        [Test]
        public void HostLostMidWaveTheOldestMemberResumesTheRobots()
        {
            using (ProductBench bench = ProductBench.Open())
            {
                Play(bench, 3, () => bench.Phones[0].Cut());
                CollectionAssert.AreEqual(new[] { 0, 1 }, bench.HostHistory, "le membre le plus ancien encore connecté est l'hôte");
                Assert.Greater(bench.Resumed, 0, "robots repris du dernier instantané");
                Assert.AreEqual(2u, bench.Phones[3].Session.State.LastMigration.NewHostSeat);
            }
        }

        [Test]
        public void ClientBackAfterTenSecondsResumesAndClientAwayOverThirtySecondsReturnsSolo()
        {
            using (ProductBench bench = ProductBench.Open())
            {
                double cutAt = double.NaN;
                uint back = 0, gone = 0;
                Play(bench, 3, () =>
                {
                    cutAt = bench.Now;
                    (back, gone) = (bench.Phones[1].Seat, bench.Phones[2].Seat);
                    bench.Phones[1].Cut();
                    bench.Phones[2].Cut();
                }, () =>
                {
                    if (bench.Phones[1].IsOffline && bench.Now - cutAt >= 10)
                    {
                        bench.Phones[1].Restore();
                    }
                }, () => bench.Phones[1].Reconnections > 0 && bench.Phones[2].ReturnedToSolo);
                Assert.AreEqual(MatchConnectionState.Connected, bench.Phones[1].Transport.State, "reprise de la place après 10 s");
                Assert.AreEqual(MatchConnectionState.Disconnected, bench.Phones[2].Transport.State, "place perdue au-delà de 30 s : retour au solo");
                List<(uint Seat, bool Connected)> seen = bench.Phones[0].SeatChanges;
                int lost = seen.IndexOf((back, false));
                Assert.GreaterOrEqual(lost, 0, "siège coupé annoncé non connecté : " + string.Join(" ", seen));
                Assert.Greater(seen.IndexOf((back, true), lost), lost, "puis connecté à la reprise");
                Assert.Contains((gone, false), seen);
                Assert.IsFalse(bench.Phones[0].Transport.IsSeatConnected(gone), "place perdue : siège non connecté pour les autres");
            }
        }

        [Test]
        public void TwoHostsLostInARow()
        {
            using (ProductBench bench = ProductBench.Open())
            {
                double tookOver = double.NaN;
                Play(bench, 3, () => bench.Phones[0].Cut(), () =>
                {
                    if (bench.Phones[1].Session.IsHost && double.IsNaN(tookOver))
                    {
                        tookOver = bench.Now;
                    }

                    WaveStateMessage wave = bench.Phones[3].Session.State.Wave;
                    if (!bench.Phones[1].IsOffline && bench.Now - tookOver >= 5 && wave.Wave == 1 && wave.Phase == MatchPhase.Encounter)
                    {
                        bench.Phones[1].Cut();
                    }

                    // Le premier hôte revient dans ses 30 s une fois le troisième membre hôte : simple membre.
                    if (bench.Phones[0].IsOffline && bench.Phones[2].Session.IsHost)
                    {
                        bench.Phones[0].Restore();
                    }
                }, () => bench.Phones[1].IsOffline);
                Assert.AreEqual(2, bench.HostHistory.LastOrDefault(), "deuxième migration : le troisième membre est l'hôte");
                Assert.Greater(bench.ResumedBy.TryGetValue(2, out int resumed) ? resumed : 0, 0, "robots repris du dernier instantané par le deuxième hôte relais");
                Assert.GreaterOrEqual(bench.Phones[3].Seen.Migrations, 2);
                Assert.IsTrue(bench.Phones[0].Reconnections > 0 && !bench.Phones[0].Session.IsHost, "le premier hôte revenu est un simple membre");
            }
        }

        /// <summary>
        /// Objets : dans la cour des quatre autres scénarios (137,6 m² jouables, au-delà des 100 m² de
        /// <c>outdoor_min_playable_area_m2</c>), un objet se pose à 15 m au moins du joueur et aucun n'y tient.
        /// Ici une salle de 12 × 8 m (intérieur : 3 à 8 m) : l'hôte propose une trousse au joueur blessé, que
        /// le serveur accepte (aucun <c>PLACEMENT_REFUSED</c>), et un joueur qui la rejoint la reçoit. Mis à terre
        /// avant de l'atteindre, il est relevé puis la ramasse, au besoin après la fin du groupe (l'objet reste
        /// <c>despawn_s</c>) : la partie continue jusqu'à l'objet accordé.
        /// </summary>
        [Test]
        public void HostProposesPickupsIndoors()
        {
            var room = new Game.Core.Testing.FakeWorldGeometry(-6f, -4f, 6f, 4f);
            room.AddWalls(2.5f);
            room.AddBox(new System.Numerics.Vector3(-5f, 0, -2.2f), new System.Numerics.Vector3(5f, 1.1f, -2.0f));
            using (ProductBench bench = ProductBench.Open(room))
            {
                bench.Pilots[3].Expose(SquadArena.Open); // blessé à découvert : la trousse est pour lui
                bench.Pilots.Take(3).ToList().ForEach(p => p.HoldFire = true);
                Play(bench, 3, null, () => bench.Pilots.ForEach(p => p.HoldFire &= bench.Phones[3].Seen.Downs == 0 && bench.Phones[3].Seen.Grants.Count == 0),
                    () => bench.Phones[3].Seen.Grants.Count > 0);
                Assert.Less(bench.Yard.PlayableArea, bench.Config.Pickups.OutdoorMinPlayableAreaSquareMeters, "salle d'intérieur");
                Assert.IsTrue(bench.Proposed.Any(p => p.Type == PickupType.Medkit), "trousse proposée au joueur blessé\n" + bench.Describe());
                Assert.IsNotEmpty(bench.Phones[3].Seen.Grants, "objet donné à un joueur qui l'a rejoint\n" + bench.Describe());
            }
        }

        /// <summary>Joue le premier groupe jusqu'à sa fin vue par <paramref name="observer"/> (voir l'ancien banc).</summary>
        private static void Play(ProductBench bench, int observer, Action midWave, Action perStep = null, Func<bool> alsoUntil = null)
        {
            ProductPhone watcher = bench.Phones[observer];
            Dictionary<uint, string> users = bench.Phones.ToDictionary(p => p.Seat, p => p.UserId);
            bench.RunUntil(() => watcher.Session.State.Wave?.Phase == MatchPhase.Encounter && watcher.Session.State.Wave.Spawns.Count > 0, 30, "composition du groupe");
            (long In, long Out)[] start = bench.Phones.Select(p => p.Bytes.Snapshot()).ToArray();
            double startedAt = bench.Now;
            bool cut = midWave == null;
            bench.RunUntil(() => watcher.Seen.EndedWaves.Contains(1) && (alsoUntil == null || alsoUntil()), EncounterTimeoutSeconds, "fin du premier groupe", () =>
            {
                if (!cut && watcher.Seen.Kills.Count > 0 && watcher.Session.State.RobotHealth.Count(h => h.Value > 0) + Alive(watcher) >= 2)
                {
                    cut = true;
                    midWave();
                }

                perStep?.Invoke();
            });
            List<KillConfirmedMessage> kills = watcher.Seen.Kills.Where(k => k.Wave == 1).Select(k => k.Kill).ToList();
            TestContext.Progress.WriteLine(Report(bench, watcher, startedAt, start, kills.Count));
            Assert.Less(Percentile(bench.ReconstructionCm, 0.95), 5, "robots reconstruits au centimètre près au pas rendu (p95, cm)");
            Assert.IsTrue(cut, "la coupure a eu lieu au milieu du groupe");
            Assert.Less(Percentile(bench.ErrorsCm, 0.95), MaxDisplayGapCm, "robots affichés au même endroit que chez l'hôte 150 ms plus tôt (p95, cm)");
            if (bench.InYard)
            {
                Assert.AreEqual(watcher.Seen.Composed, bench.Placed.Select(p => p.Robot).Distinct().Count(), "cour : chaque robot composé est placé");
            }

            double seconds = bench.Now - startedAt;
            foreach (ProductPhone phone in bench.Phones)
            {
                Assert.AreEqual(0, phone.Transport.RejectedMessages + phone.Transport.UnresolvedDeltas, "téléphone " + phone.Index + " : tout se décode, chaque variation a sa base");
                CollectionAssert.IsEmpty(phone.Seen.Errors.Keys.Except(Races), "téléphone " + phone.Index + " : MatchError hors des courses admises");
                CheckRaces(phone);
                (long In, long Out) end = phone.Bytes.Snapshot();
                Assert.Less((end.In - start[phone.Index].In) * 8 / seconds / 1000, MaxKbitPerSecond, "téléphone " + phone.Index + " : reçu (kbit/s)");
                Assert.Less((end.Out - start[phone.Index].Out) * 8 / seconds / 1000, MaxKbitPerSecond, "téléphone " + phone.Index + " : envoyé (kbit/s)");
            }

            CollectionAssert.AreEquivalent(watcher.Seen.FirstEncounter.Spawns.Select(s => s.RobotId), kills.Select(k => k.RobotId), "chaque robot placé est détruit, une fois");
            Settlement.Check(bench, watcher, users, kills);
        }

        /// <summary>
        /// Courses plafonnées : au plus un <c>ROBOT_DESTROYED</c> par kill reçu ; au plus un <c>NOT_ALIVE</c> du
        /// tireur ou du ramasseur par mise à terre du joueur ; au plus un <c>NOT_ALIVE</c> en tout par mise à terre
        /// ou départ d'un siège annoncé au téléphone (les siennes comprises).
        /// </summary>
        private static void CheckRaces(ProductPhone phone)
        {
            int Count(string key) => phone.Seen.ErrorPaths.Where(e => e.Key.StartsWith(key, StringComparison.Ordinal)).Sum(e => e.Value);
            string paths = "téléphone " + phone.Index + " : " + string.Join(", ", phone.Seen.ErrorPaths.Select(e => e.Key + " ×" + e.Value));
            Assert.LessOrEqual(Count("ROBOT_DESTROYED"), phone.Seen.Kills.Count, paths + " ; kills reçus " + phone.Seen.Kills.Count);
            int downs = phone.Seen.Downs;
            Assert.LessOrEqual(Count("NOT_ALIVE : le tireur") + Count("NOT_ALIVE : le joueur"), downs, paths + " ; mises à terre du joueur " + downs);
            int departures = phone.SeatChanges.Count(c => !c.Connected);
            Assert.LessOrEqual(Count("NOT_ALIVE"), phone.Seen.SeatDowns + departures, paths + $" ; mises à terre vues {phone.Seen.SeatDowns}, départs {departures}");
        }

        /// <summary>Robots du groupe pas encore touchés (vie inconnue du téléphone).</summary>
        private static int Alive(ProductPhone phone) =>
            phone.Session.State.Wave.Spawns.Count(s => !phone.Session.State.RobotHealth.ContainsKey(s.RobotId));

        private static string Report(ProductBench bench, ProductPhone watcher, double startedAt, (long In, long Out)[] start, int killed)
        {
            string Pct(List<double> values) => string.Join(" / ", new[] { 0.5, 0.95, 0.99, 1 }.Select(q => Percentile(values, q).ToString("F1", CultureInfo.InvariantCulture)));
            double seconds = bench.Now - startedAt;
            HashSet<uint> placed = bench.Placed.Select(p => p.Robot).ToHashSet();
            IEnumerable<string> windows = bench.ErrorTimes.Select((t, n) => (Window: (int)((t - startedAt) / 5), Cm: bench.ErrorsCm[n])).GroupBy(e => e.Window)
                .Select(g => (g.Key * 5) + "-" + ((g.Key * 5) + 5) + " s : " + Percentile(g.Select(e => e.Cm).ToList(), 0.95).ToString("F1", CultureInfo.InvariantCulture));
            var lines = new List<string>
            {
                $"MESURÉ (produit) contre Nakama : {placed.Count} robots placés sur {watcher.Seen.Composed} composés, {watcher.Seen.FirstEncounter.Spawns.Count} gardés par le serveur, {killed} détruits, en {seconds:F1} s",
                "  placements (robot@s depuis le combat, /hN : par le téléphone N) : " + string.Join(" ", bench.Placed.Select(p => p.Robot + "@" + (p.At - startedAt).ToString("F1", CultureInfo.InvariantCulture) + (p.Phone == 0 ? string.Empty : "/h" + p.Phone))),
                $"  objets proposés {bench.Proposed.Count} [{string.Join(" ", bench.Proposed.Select(p => p.PickupId + ":" + p.Type))}], accordés {watcher.Seen.Grants.Count} [{string.Join(" ", watcher.Seen.Grants.Select(g => g.PickupId + "→" + g.Seat))}]",
                $"  hôtes successifs [{string.Join(" ", bench.HostHistory)}], robots repris {bench.Resumed}",
                $"  écart robot affiché / hôte, en cm, médiane / p95 / p99 / max : à t − 150 ms {Pct(bench.ErrorsCm)} ({bench.ErrorsCm.Count} mesures) ; au pas rendu {Pct(bench.ReconstructionCm)} ({bench.ReconstructionCm.Count})",
                "  p95 de l'écart à t − 150 ms par tranche de 5 s depuis le combat : " + string.Join(" ; ", windows),
                "  retards de la boucle du banc (> 50 ms, s@s depuis le combat) : " + string.Join(" ", bench.Stalls.Where(s => s.At >= startedAt - 5)
                    .Select(s => s.Late.ToString("F2", CultureInfo.InvariantCulture) + "@" + (s.At - startedAt).ToString("F1", CultureInfo.InvariantCulture)).Take(20)),
                "  MatchError : " + string.Join(" ", bench.Phones.Select(p => p.Index + "[" + string.Join(" ", p.Seen.Errors.Select(e => e.Key + ":" + e.Value)) + "]")),
            };
            foreach (ProductPhone phone in bench.Phones)
            {
                (long In, long Out) end = phone.Bytes.Snapshot();
                lines.Add($"  téléphone {phone.Index} : reçu {(end.In - start[phone.Index].In) * 8 / seconds / 1000:F1} kbit/s, envoyé {(end.Out - start[phone.Index].Out) * 8 / seconds / 1000:F1} kbit/s");
            }

            lines.Add(bench.Describe());
            return string.Join("\n", lines);
        }

        private static double Percentile(List<double> values, double q)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))];
        }

        /// <summary>Règlement en base, lu dans le conteneur PostgreSQL du banc (même contrôle que l'ancien banc).</summary>
        private static class Settlement
        {
            /// <summary>
            /// Règle du serveur (<c>Squad.settle</c>, <c>server/internal/squad/waves.go</c>) : à la fin d'un groupe,
            /// une rencontre <c>completed</c> rattachée au match est écrite pour chaque membre encore dans ses places
            /// et pour chaque joueur qui y a un événement (kill, assistance, mort sans relève, prêt d'arme), même à
            /// 0 point : la mort y enregistre le score de la série (spec, section 2 ; ADR 0008, point 7).
            /// Les entrées sont ce que le téléphone <paramref name="watcher"/> a reçu pendant le premier groupe.
            /// </summary>
            public static void Check(ProductBench bench, ProductPhone watcher, IReadOnlyDictionary<uint, string> users, IReadOnlyList<KillConfirmedMessage> kills)
            {
                var assist = new StreakScore(bench.Config.Player, bench.Config.Robots);
                var points = users.Values.ToDictionary(u => u, _ => 0L);
                var killCount = users.Values.ToDictionary(u => u, _ => 0L);
                var settled = new HashSet<uint>(watcher.Seen.MembersAtEnd[1]);
                foreach (KillConfirmedMessage kill in kills)
                {
                    points[users[kill.BySeat]] += kill.Points;
                    killCount[users[kill.BySeat]]++;
                    settled.Add(kill.BySeat);
                    foreach (uint seat in kill.AssistSeats)
                    {
                        points[users[seat]] += assist.AssistPoints(kill.Points);
                        settled.Add(seat);
                    }
                }

                settled.UnionWith(watcher.Seen.Deaths.Where(d => d.Wave == 1).Select(d => d.Seat));
                HashSet<uint> crates = bench.Proposed.Where(p => p.Type == PickupType.WeaponCrate).Select(p => p.PickupId).ToHashSet();
                settled.UnionWith(watcher.Seen.GrantsByWave.Where(g => g.Wave == 1 && crates.Contains(g.PickupId)).Select(g => g.Seat));
                TestContext.Progress.WriteLine($"  réglés attendus : membres à la fin [{string.Join(" ", watcher.Seen.MembersAtEnd[1].OrderBy(s => s))}], " +
                    $"morts [{string.Join(" ", watcher.Seen.Deaths.Select(d => d.Seat + "@" + d.Wave))}]");
                string expected = string.Join("\n", users.OrderBy(u => u.Value, StringComparer.Ordinal).Select(u =>
                    $"{u.Value}|{points[u.Value]}|{killCount[u.Value]}|{(settled.Contains(u.Key) ? 1 : 0)}|{points[u.Value]}"));
                string sql = "SELECT p.user_id, p.xp, p.total_kills, " +
                    $"(SELECT count(*) FROM encounters e WHERE e.user_id = p.user_id AND e.match_id = '{bench.MatchId}' AND e.status = 'completed'), " +
                    "(SELECT COALESCE(sum((e.result->'output'->>'points')::bigint), 0) FROM encounters e WHERE e.user_id = p.user_id AND e.status = 'completed') " +
                    $"FROM player_state p WHERE p.user_id IN ({string.Join(",", users.Values.Select(u => "'" + u + "'"))}) ORDER BY p.user_id";
                string got = null;
                var watch = Stopwatch.StartNew();
                while (watch.Elapsed.TotalSeconds < 20 && (got = Psql(sql)) != expected)
                {
                    System.Threading.Thread.Sleep(500);
                }

                TestContext.Progress.WriteLine("  règlement en base (joueur|xp|kills|rencontres réglées du match|points réglés) :\n" + got);
                Assert.AreEqual(expected, got, "règlement en base");
                System.Threading.Thread.Sleep(1000); // rien ne doit s'y ajouter après coup (règlement en double, groupe suivant)
                Assert.AreEqual(expected, Psql(sql), "règlement en base, relu 1 s plus tard");
            }

            private static string Psql(string sql)
            {
                var start = new ProcessStartInfo("docker", "exec -i " + Environment.GetEnvironmentVariable("UNBOT_SQUAD_PG") + " psql -U postgres -d nakama -At -v ON_ERROR_STOP=1")
                {
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                };
                using (Process psql = Process.Start(start))
                {
                    psql.StandardInput.Write(sql);
                    psql.StandardInput.Close();
                    string output = psql.StandardOutput.ReadToEnd();
                    string error = psql.StandardError.ReadToEnd();
                    psql.WaitForExit();
                    Assert.AreEqual(0, psql.ExitCode, "psql : " + error);
                    return output.Trim();
                }
            }
        }
    }
}
