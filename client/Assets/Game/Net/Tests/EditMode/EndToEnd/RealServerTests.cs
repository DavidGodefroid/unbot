using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.Balance;
using Game.Core.Contracts;
using NUnit.Framework;

namespace Game.Net.Tests.EndToEnd
{
    /// <summary>
    /// Bout en bout contre un VRAI serveur Nakama chargé du module d'Unbot, par HTTP pur. Ignoré
    /// sans la variable d'environnement <c>UNBOT_E2E_URL</c> (par exemple
    /// <c>http://127.0.0.1:7350</c> après <c>docker compose --profile module up -d --wait</c> dans
    /// <c>server/</c>). <c>UNBOT_E2E_SERVER_KEY</c> donne la clé de serveur si ce n'est pas celle,
    /// publique, du docker-compose de développement. Chaque test crée son propre compte.
    /// </summary>
    public sealed class RealServerTests
    {
        /// <summary>Cellule de résolution 9 du centre de Paris (48.8566, 2.3522), calculée par H3.</summary>
        internal const string Cell = "891fb466257ffff";

        private HttpRpcTransport _transport;
        private RpcBackend _backend;

        internal static BalanceConfig Balance => BalanceLoader.LoadFromDirectory(FindBalance());

        [SetUp]
        public void SetUp()
        {
            _transport = Connect();
            _backend = new RpcBackend(_transport);
        }

        [TearDown]
        public void TearDown()
        {
            _transport?.Dispose();
        }

        [Test]
        public void ProfileCellAndLeaderboards()
        {
            Assert.IsFalse(_backend.IsOnline);

            PlayerProfile profile = Ok(_backend.GetProfileAsync(CancellationToken.None));

            Assert.IsTrue(_backend.IsOnline);
            Assert.AreEqual(1, _transport.Authentications, "pas de session : une authentification par appareil, puis l'appel est refait");
            Assert.AreEqual(1, profile.Level);
            Assert.AreEqual(0L, profile.Xp);
            Assert.IsNotEmpty(profile.UserId);
            Assert.IsNotEmpty(profile.DisplayName);
            CollectionAssert.AreEqual(new[] { WeaponId.Pistol }, profile.UnlockedWeapons);
            Assert.IsFalse(profile.ExcludedFromLeaderboards);

            CellInfo cell = Ok(_backend.EnterCellAsync(Cell, CancellationToken.None));
            Assert.AreEqual(Cell, cell.Cell);
            Assert.That(cell.ThreatLevel, Is.InRange(1, 5));
            Assert.That(cell.PeriodEndsAt, Is.GreaterThan(DateTimeOffset.UtcNow).And.LessThan(DateTimeOffset.UtcNow.AddMinutes(31)));

            Assert.AreEqual(BackendErrorCode.InvalidArgument, Wait(_backend.EnterCellAsync("pas-une-cellule", CancellationToken.None)).Error);

            foreach (LeaderboardKind kind in new[] { LeaderboardKind.Weekly, LeaderboardKind.BestStreak })
            {
                LeaderboardPage page = Ok(_backend.GetLeaderboardAsync(kind, string.Empty, CancellationToken.None));
                Assert.AreEqual(kind, page.Kind);
                Assert.IsNull(page.Own, "un compte neuf n'est pas classé");
            }
        }

        [Test]
        public void ExpiredSessionIsRenewedTransparently()
        {
            PlayerProfile before = Ok(_backend.GetProfileAsync(CancellationToken.None));
            _transport.CorruptSession();

            PlayerProfile after = Ok(_backend.GetProfileAsync(CancellationToken.None));

            Assert.AreEqual(before.UserId, after.UserId, "le même identifiant d'appareil retrouve le même compte");
            Assert.AreEqual(2, _transport.Authentications);
        }

        [Test]
        public void HonestCompletionIsCreditedAndReplayIsHarmless()
        {
            Ok(_backend.GetProfileAsync(CancellationToken.None));
            var request = new EncounterRequest { Cell = Cell, PlayableAreaM2 = 34.5f, DeviceTier = DeviceTier.A };
            var clock = Stopwatch.StartNew();
            Encounter encounter = Ok(_backend.RequestEncounterAsync(request, CancellationToken.None));

            Assert.IsNotEmpty(encounter.EncounterId);
            Assert.Less(encounter.Seed, 1UL << 63);
            Assert.AreEqual(1, encounter.Wave);
            Assert.IsNotEmpty(encounter.Robots);
            Assert.That(encounter.ExpiresAt, Is.GreaterThan(DateTimeOffset.UtcNow.AddMinutes(59)).And.LessThan(DateTimeOffset.UtcNow.AddMinutes(61)));

            EncounterSummary summary = HonestSummary(encounter, Balance);
            WaitUntilPlayed(clock, summary);
            string sent = RpcCodec.Encode(summary);
            BackendResult<EncounterReward> credited = Wait(_backend.CompleteEncounterAsync(summary, CancellationToken.None));

            Assert.IsTrue(credited.IsSuccess, "résumé honnête refusé.\nentrée : " + sent + "\nréponse : " + credited.Error + " " + credited.Message);
            EncounterReward reward = credited.Value;
            Assert.Greater(reward.Points, 0);
            Assert.Greater(reward.XpTotal, 0L);
            Assert.AreEqual((long)reward.Points, reward.StreakScore);

            PlayerProfile profile = Ok(_backend.GetProfileAsync(CancellationToken.None));
            Assert.AreEqual(reward.XpTotal, profile.Xp);
            Assert.AreEqual(reward.Level, profile.Level);
            Assert.AreEqual((long)summary.Kills.Count, profile.TotalKills);
            LeaderboardPage weekly = Ok(_backend.GetLeaderboardAsync(LeaderboardKind.Weekly, string.Empty, CancellationToken.None));
            Assert.IsNotNull(weekly.Own, "le joueur crédité est classé");
            Assert.AreEqual((long)reward.Points, weekly.Own.Score);

            // Rejeu du même résumé : sortie d'origine (règle cible) ou ALREADY_COMPLETED (repli) ;
            // dans les deux cas rien n'est crédité deux fois.
            BackendResult<EncounterReward> replay = Wait(_backend.CompleteEncounterAsync(summary, CancellationToken.None));
            TestContext.WriteLine("rejeu d'une complétion déjà créditée : " + Describe(replay));
            Assert.That(replay.IsSuccess ? replay.Value.XpTotal == reward.XpTotal : replay.Error == BackendErrorCode.AlreadyCompleted, Describe(replay));
            Assert.AreEqual(reward.XpTotal, Ok(_backend.GetProfileAsync(CancellationToken.None)).Xp, "le rejeu ne crédite rien");

            // La série continue : le groupe suivant est le deuxième (docs/rpc.md, « wave »).
            Encounter next = Ok(_backend.RequestEncounterAsync(request, CancellationToken.None));
            Assert.AreNotEqual(encounter.EncounterId, next.EncounterId);
            Assert.AreEqual(2, next.Wave);
        }

        [Test]
        public void CompletionWhoseAnswerIsLostIsReplayedWithoutDoubleCredit()
        {
            Ok(_backend.GetProfileAsync(CancellationToken.None));
            var clock = Stopwatch.StartNew();
            Encounter encounter = Ok(_backend.RequestEncounterAsync(new EncounterRequest { PlayableAreaM2 = 20f, DeviceTier = DeviceTier.B }, CancellationToken.None));
            EncounterSummary summary = HonestSummary(encounter, Balance);
            WaitUntilPlayed(clock, summary);

            _transport.ResponsesToLose = 1;
            BackendResult<EncounterReward> result = Wait(_backend.CompleteEncounterAsync(summary, CancellationToken.None));

            TestContext.WriteLine("complétion dont la première réponse est perdue : " + Describe(result));
            Assert.That(result.IsSuccess || (result.Error == BackendErrorCode.AlreadyCompleted && result.Message == RpcBackend.SettledWithoutReward), Describe(result));
            Assert.AreEqual(0, _backend.PendingCompletionCount);
            PlayerProfile profile = Ok(_backend.GetProfileAsync(CancellationToken.None));
            Assert.Greater(profile.Xp, 0L, "la première tentative a bien été créditée par le serveur");
            Assert.AreEqual((long)summary.Kills.Count, profile.TotalKills, "une seule fois");
            if (result.IsSuccess)
            {
                Assert.AreEqual(profile.Xp, result.Value.XpTotal);
            }
        }

        [Test]
        public void ImpossiblyFastSummaryIsRejected()
        {
            Ok(_backend.GetProfileAsync(CancellationToken.None));
            Encounter encounter = Ok(_backend.RequestEncounterAsync(new EncounterRequest { PlayableAreaM2 = 20f }, CancellationToken.None));
            EncounterSummary summary = HonestSummary(encounter, Balance);
            summary.DurationMs = 1;
            foreach (EncounterKill kill in summary.Kills)
            {
                kill.AtMs = 0;
            }

            BackendResult<EncounterReward> result = Wait(_backend.CompleteEncounterAsync(summary, CancellationToken.None));

            Assert.AreEqual(BackendErrorCode.Implausible, result.Error, Describe(result));
            Assert.AreEqual(0L, Ok(_backend.GetProfileAsync(CancellationToken.None)).Xp);
        }

        /// <summary>
        /// Résumé d'un combat honnête et sans éclat, au pistolet seul : chaque robot reçoit, sans
        /// point faible, les balles qu'il faut pour épuiser sa vie, tirées à la cadence de l'arme.
        /// </summary>
        internal static EncounterSummary HonestSummary(Encounter encounter, BalanceConfig balance)
        {
            WeaponConfig pistol = balance.Weapons[WeaponId.Pistol];
            double intervalMs = 1000.0 / pistol.FireRatePerSecond;
            var kills = new List<EncounterKill>();
            int shots = 0;
            foreach (EncounterRobot robot in encounter.Robots)
            {
                shots += (int)Math.Ceiling(balance.Robots[robot.Type].Health / (double)pistol.Damage) + 1;
                kills.Add(new EncounterKill { RobotId = robot.RobotId, Weapon = WeaponId.Pistol, WeakPoint = false, AtMs = (int)Math.Ceiling(shots * intervalMs) });
            }

            return new EncounterSummary
            {
                EncounterId = encounter.EncounterId,
                DurationMs = (int)Math.Ceiling(shots * intervalMs) + 400,
                ShotsFired = shots,
                Kills = kills,
                DamageTaken = 12,
                Died = false,
            };
        }

        internal static HttpRpcTransport Connect()
        {
            string url = Environment.GetEnvironmentVariable("UNBOT_E2E_URL");
            if (string.IsNullOrEmpty(url))
            {
                Assert.Ignore("UNBOT_E2E_URL absent : pas de serveur réel, test de bout en bout ignoré.");
            }

            string key = Environment.GetEnvironmentVariable("UNBOT_E2E_SERVER_KEY");
            return new HttpRpcTransport(url, string.IsNullOrEmpty(key) ? "dev-only-server-key" : key, "e2e-" + Guid.NewGuid().ToString("N"));
        }

        internal static T Ok<T>(Task<BackendResult<T>> call)
            where T : class
        {
            BackendResult<T> result = Wait(call);
            Assert.IsTrue(result.IsSuccess, Describe(result));
            return result.Value;
        }

        internal static BackendResult<T> Wait<T>(Task<BackendResult<T>> call)
            where T : class
        {
            Assert.IsTrue(call.Wait(TimeSpan.FromSeconds(30)), "l'appel ne s'est pas terminé");
            return call.Result;
        }

        internal static string Describe<T>(BackendResult<T> result)
            where T : class
        {
            return result.IsSuccess ? "succès" : result.Error + " (" + result.Message + ")";
        }

        /// <summary>Le serveur refuse une durée supérieure au temps réellement écoulé depuis la demande :
        /// le test attend donc que le combat ait eu le temps d'avoir lieu.</summary>
        private static void WaitUntilPlayed(Stopwatch sinceRequest, EncounterSummary summary)
        {
            long remaining = summary.DurationMs + 100 - sinceRequest.ElapsedMilliseconds;
            if (remaining > 0)
            {
                Thread.Sleep((int)remaining);
            }
        }

        private static string FindBalance()
        {
            foreach (string start in new[] { Environment.GetEnvironmentVariable("UNBOT_ROOT"), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                for (DirectoryInfo dir = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start); dir != null; dir = dir.Parent)
                {
                    string candidate = Path.Combine(dir.FullName, "balance");
                    if (Directory.Exists(Path.Combine(candidate, "schema")))
                    {
                        return candidate;
                    }
                }
            }

            throw new DirectoryNotFoundException("balance/ introuvable : lancer depuis le dépôt ou définir UNBOT_ROOT.");
        }
    }
}
