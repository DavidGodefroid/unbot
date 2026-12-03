using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Game.Core.Contracts;
using Game.Core.Player;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Squad
{
    /// <summary>
    /// Critère automatique de M5 (section 10) : « quatre clients simulés terminent une rencontre, y
    /// compris avec perte de l'hôte », contre un VRAI Nakama 3.42.0 et le module Go du dépôt. Lancé par
    /// <c>tools/squad-sim/run.sh</c> ; ignoré sans <c>UNBOT_E2E_URL</c> et <c>UNBOT_SQUAD_PG</c>. Chaque
    /// scénario joue le premier groupe jusqu'à sa destruction, puis vérifie le règlement en base de
    /// chaque joueur contre les <c>KillConfirmed</c> reçus par un téléphone resté connecté.
    /// </summary>
    public sealed class SquadEncounterTests
    {
        private const double EncounterTimeoutSeconds = 300;

        [Test]
        public void FourClientsFinishAnEncounter()
        {
            using (SquadBench bench = SquadBench.Open())
            {
                // Le joueur imprudent reste debout à découvert ; les autres, à couvert, ne tirent qu'une fois
                // qu'il est à terre : sans cela, les robots meurent avant d'avoir pu le mettre à terre.
                bench.Bots[3].Expose(SquadArena.Open);
                bench.Bots.Take(3).ToList().ForEach(b => b.HoldFire = true);
                Play(bench, 3, null, () => bench.Bots.ForEach(b => b.HoldFire &= bench.Phones[3].Downs == 0));
                Assert.IsTrue(bench.Hosts[0] != null && bench.FormerHosts.Count == 0, "l'hôte d'origine a tenu tout le groupe");
                Assert.Greater(bench.Phones[3].Downs, 0, "le joueur imprudent a été mis à terre\n" + bench.Describe());
                Assert.Greater(bench.Phones[3].Revives, 0, "puis relevé par un coéquipier\n" + bench.Describe());
            }
        }

        [Test]
        public void HostLostMidWaveTheOldestMemberResumesTheRobots()
        {
            using (SquadBench bench = SquadBench.Open())
            {
                Play(bench, 3, () => bench.Phones[0].Cut());
                SquadHost resumed = bench.Hosts[1];
                Assert.IsNotNull(resumed, "le membre le plus ancien encore connecté est l'hôte");
                Assert.Greater(resumed.Resumed, 0, "robots repris du dernier instantané");
                Assert.AreEqual(2u, bench.Phones[3].LastMigration.NewHostSeat);
            }
        }

        [Test]
        public void ClientBackAfterTenSecondsResumesAndClientAwayOverThirtySecondsReturnsSolo()
        {
            using (SquadBench bench = SquadBench.Open())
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
                List<(uint Seat, bool Connected)> seen = bench.Phones[0].SeatChanges; // ADR 0014, vu par un coéquipier resté
                int lost = seen.IndexOf((back, false));
                Assert.GreaterOrEqual(lost, 0, "siège coupé annoncé non connecté : " + string.Join(" ", seen));
                Assert.Greater(seen.IndexOf((back, true), lost), lost, "puis connecté à la reprise");
                Assert.Contains((gone, false), seen);
                Assert.IsFalse(bench.Phones[0].Transport.IsSeatConnected(gone));
            }
        }

        [Test]
        public void TwoHostsLostInARow()
        {
            using (SquadBench bench = SquadBench.Open())
            {
                double tookOver = double.NaN;
                Play(bench, 3, () => bench.Phones[0].Cut(), () =>
                {
                    if (bench.Hosts[1] != null && double.IsNaN(tookOver))
                    {
                        tookOver = bench.Now;
                    }

                    WaveStateMessage wave = bench.Phones[3].Wave;
                    if (!bench.Phones[1].IsOffline && bench.Now - tookOver >= 5 && wave.Wave == 1 && wave.Phase == MatchPhase.Encounter)
                    {
                        bench.Phones[1].Cut();
                    }

                    // Le premier hôte revient dans ses 30 s, une fois le troisième membre devenu hôte : il
                    // reprend sa place sans reprendre l'hôte (le serveur garde un hôte connecté).
                    if (bench.Phones[0].IsOffline && bench.Hosts[2] != null)
                    {
                        bench.Phones[0].Restore();
                    }
                }, () => bench.Phones[1].IsOffline);
                Assert.IsNotNull(bench.Hosts[2], "deuxième migration : le troisième membre est l'hôte");
                Assert.Greater(bench.Hosts[2].Resumed, 0, "robots repris du dernier instantané du deuxième hôte");
                Assert.GreaterOrEqual(bench.Phones[3].Migrations, 2);
                Assert.IsTrue(bench.Phones[0].Reconnections > 0 && bench.Hosts[0] == null, "le premier hôte revenu est un simple membre");
            }
        }

        /// <summary>
        /// Joue le premier groupe jusqu'à sa fin vue par <paramref name="observer"/>. <paramref name="midWave"/>
        /// est appelé une fois, au premier kill, quand deux robots au moins restent en vie ; <paramref name="perStep"/>
        /// à chaque pas ; la partie continue tant que <paramref name="alsoUntil"/> est faux.
        /// </summary>
        private static void Play(SquadBench bench, int observer, Action midWave, Action perStep = null, Func<bool> alsoUntil = null)
        {
            SquadPhone watcher = bench.Phones[observer];
            Dictionary<uint, string> users = bench.Phones.ToDictionary(p => p.Seat, p => p.UserId);
            bench.RunUntil(() => watcher.Wave?.Phase == MatchPhase.Encounter && watcher.Wave.Spawns.Count > 0, 30, "composition du groupe");
            (long In, long Out)[] start = bench.Phones.Select(p => p.Bytes.Snapshot()).ToArray();
            double startedAt = bench.Now;
            int robots = watcher.Wave.Spawns.Count;
            bool cut = midWave == null;
            bench.RunUntil(() => watcher.EndedWaves.Contains(1) && (alsoUntil == null || alsoUntil()), EncounterTimeoutSeconds, "fin du premier groupe", () =>
            {
                if (!cut && watcher.Kills.Count > 0 && watcher.RobotHealth.Count(h => h.Value > 0) >= 2)
                {
                    cut = true;
                    midWave();
                }

                perStep?.Invoke();
            });
            double seconds = bench.Now - startedAt;
            TestContext.Progress.WriteLine(Report(bench, robots, watcher.FirstEncounter.Spawns.Count, seconds, start));
            Assert.IsTrue(cut, "la coupure a eu lieu au milieu du groupe");
            // Pas le critère de 10 cm du test sur appareil : un garde-fou contre une erreur de repère ou d'horloge.
            Assert.Less(Percentile(bench.ErrorsCm, 0.95), 50, "robots affichés au même endroit que chez l'hôte 150 ms plus tôt (p95, cm)");
            Assert.Less(Percentile(bench.ReconstructionCm, 0.95), 5, "robots reconstruits au centimètre près au pas rendu (p95, cm)");
            foreach (SquadPhone phone in bench.Phones)
            {
                Assert.AreEqual(0, phone.Transport.RejectedMessages + phone.Transport.UnresolvedDeltas, "téléphone " + phone.Index + " : tout se décode, chaque variation a sa base");
                Assert.IsFalse(phone.Errors.ContainsKey("UNKNOWN_SHOT"), "téléphone " + phone.Index + " : aucun DamageReport pour un tir inconnu du serveur (l'hôte ne répond qu'au relais)");
            }

            List<KillConfirmedMessage> kills = watcher.Kills.Where(k => k.Wave == 1).Select(k => k.Kill).ToList();
            CollectionAssert.AreEquivalent(watcher.FirstEncounter.Spawns.Select(s => s.RobotId), kills.Select(k => k.RobotId), "chaque robot placé est détruit, une fois");
            SquadSettlement.Check(bench, users, kills);
        }

        private static string Report(SquadBench bench, int composed, int placed, double seconds, (long In, long Out)[] start)
        {
            string Pct(List<double> values) => string.Join(" / ", new[] { 0.5, 0.95, 0.99, 1 }.Select(q => Percentile(values, q).ToString("F1", CultureInfo.InvariantCulture)));
            var lines = new List<string>
            {
                $"MESURÉ contre Nakama : {placed} robots placés et détruits ({composed} composés) en {seconds:F1} s",
                $"  écart robot affiché / hôte, en cm, médiane / p95 / p99 / max : à t − 150 ms {Pct(bench.ErrorsCm)} ({bench.ErrorsCm.Count} mesures) ; " +
                $"au pas de l'hôte rendu {Pct(bench.ReconstructionCm)} ({bench.ReconstructionCm.Count})",
            };
            foreach (SquadPhone phone in bench.Phones)
            {
                (long In, long Out) end = phone.Bytes.Snapshot();
                lines.Add($"  téléphone {phone.Index} : reçu {(end.In - start[phone.Index].In) * 8 / seconds / 1000:F1} kbit/s, envoyé {(end.Out - start[phone.Index].Out) * 8 / seconds / 1000:F1} kbit/s");
            }

            foreach (SquadHost host in bench.FormerHosts.Concat(bench.Hosts.Where(h => h != null)))
            {
                lines.Add($"  hôte : {host.FireIntents} tirs de robots, {host.Resumed} robots repris, écart de lacet à la reprise en rad, yaw lu en radians / en degrés [{string.Join(" ", host.ResumeYawErrors.Select(e => e.Radians.ToString("F2", CultureInfo.InvariantCulture) + "/" + e.Degrees.ToString("F2", CultureInfo.InvariantCulture)))}]");
            }

            lines.Add(bench.Describe());
            return string.Join("\n", lines);
        }

        private static double Percentile(List<double> values, double q)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))];
        }
    }

    /// <summary>Règlement en base, lu dans le conteneur PostgreSQL du banc (<c>UNBOT_SQUAD_PG</c>).</summary>
    internal static class SquadSettlement
    {
        /// <summary>
        /// Pour chaque joueur : expérience = points des <c>KillConfirmed</c> (au tireur, part d'assistance
        /// de <see cref="StreakScore.AssistPoints"/> aux sièges cités), robots détruits = ses kills, au plus
        /// une rencontre réglée pour ce match (une exactement s'il a joué), et somme des points des
        /// rencontres réglées = expérience. Le règlement est asynchrone : 20 s pour l'atteindre.
        /// </summary>
        public static void Check(SquadBench bench, IReadOnlyDictionary<uint, string> users, IReadOnlyList<KillConfirmedMessage> kills)
        {
            var assist = new StreakScore(bench.Config.Player, bench.Config.Robots);
            var points = users.Values.ToDictionary(u => u, _ => 0L);
            var killCount = users.Values.ToDictionary(u => u, _ => 0L);
            foreach (KillConfirmedMessage kill in kills)
            {
                points[users[kill.BySeat]] += kill.Points;
                killCount[users[kill.BySeat]]++;
                foreach (uint seat in kill.AssistSeats)
                {
                    points[users[seat]] += assist.AssistPoints(kill.Points);
                }
            }

            string expected = string.Join("\n", users.Values.OrderBy(u => u, StringComparer.Ordinal).Select(u =>
                $"{u}|{points[u]}|{killCount[u]}|{(points[u] > 0 ? 1 : 0)}|{points[u]}"));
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
