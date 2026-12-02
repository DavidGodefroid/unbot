using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core.Contracts;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    public sealed class MatchErrorsTests
    {
        [Test]
        public void EveryCodeOfTheRpcDocumentIsKnown()
        {
            string doc = File.ReadAllText(Path.Combine(FindRepository(), "docs", "rpc.md"));
            int start = doc.IndexOf("## Erreurs de match", StringComparison.Ordinal);
            Assert.GreaterOrEqual(start, 0, "section « Erreurs de match » de docs/rpc.md");
            int end = doc.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
            string section = end < 0 ? doc.Substring(start) : doc.Substring(start, end - start);
            List<string> documented = Regex.Matches(section, @"^\| `([A-Z_]+)` \|", RegexOptions.Multiline).Cast<System.Text.RegularExpressions.Match>()
                .Select(m => m.Groups[1].Value).ToList();

            Assert.Greater(documented.Count, 10);
            CollectionAssert.AreEqual(documented, MatchErrors.WireCodes, "même liste, même ordre que docs/rpc.md");
            CollectionAssert.AllItemsAreUnique(documented.Select(MatchErrors.Parse));
            CollectionAssert.DoesNotContain(documented.Select(MatchErrors.Parse), MatchErrorCode.Unknown);
            Assert.AreEqual(documented.Count + 1, Enum.GetValues(typeof(MatchErrorCode)).Length, "une valeur par code, plus Unknown");
        }

        [Test]
        public void CodesRoundTripAndLaterCodesAreUnknown()
        {
            foreach (MatchErrorCode code in Enum.GetValues(typeof(MatchErrorCode)).Cast<MatchErrorCode>().Where(c => c != MatchErrorCode.Unknown))
            {
                Assert.AreEqual(code, MatchErrors.Parse(MatchErrors.ToWire(code)));
            }

            Assert.AreEqual(MatchErrorCode.FireRate, MatchErrors.CodeOf(new MatchErrorMessage { Code = "FIRE_RATE" }));
            Assert.AreEqual(MatchErrorCode.Unknown, MatchErrors.Parse("AJOUTÉ_PAR_UNE_ADR_FUTURE"));
            Assert.AreEqual(MatchErrorCode.Unknown, MatchErrors.Parse("fire_rate"), "casse exacte");
            Assert.AreEqual(MatchErrorCode.Unknown, MatchErrors.CodeOf(null));
            Assert.AreEqual(string.Empty, MatchErrors.ToWire(MatchErrorCode.Unknown));
        }

        /// <summary>Racine du dépôt : UNBOT_ROOT, sinon en remontant depuis le dossier courant (client/ sous Unity).</summary>
        private static string FindRepository()
        {
            foreach (string start in new[] { Environment.GetEnvironmentVariable("UNBOT_ROOT"), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                for (DirectoryInfo dir = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start); dir != null; dir = dir.Parent)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "docs", "rpc.md")))
                    {
                        return dir.FullName;
                    }
                }
            }

            throw new DirectoryNotFoundException("docs/rpc.md introuvable : lancer depuis le dépôt ou définir UNBOT_ROOT.");
        }
    }
}
