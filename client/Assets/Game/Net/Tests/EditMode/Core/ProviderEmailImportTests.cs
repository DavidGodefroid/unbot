using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Game.Net.Tests
{
    /// <summary>
    /// Vie privée (section 7, #272) : aucune liaison ni authentification Apple ou Google ne laisse
    /// le SDK Nakama importer l'adresse électronique du compte. Le SDK 3.23.0 passe
    /// <c>importEmail = true</c> par défaut (<c>Nakama/Client.cs</c>, surcharges sans ce paramètre).
    /// TEST DE SOURCE : l'adaptateur du SDK (<c>NakamaRpcTransport*.cs</c>) ne se compile pas hors
    /// Unity et <c>IClient</c> a trop de membres pour un faux client. Le test lit donc le C# de
    /// <c>client/Assets/Game/</c> (hors dossiers <c>Tests/</c>) : dans tout fichier qui utilise
    /// l'espace de noms <c>Nakama</c>, chaque appel de membre <c>LinkAppleAsync</c>,
    /// <c>LinkGoogleAsync</c>, <c>AuthenticateAppleAsync</c> ou <c>AuthenticateGoogleAsync</c> doit
    /// passer l'argument nommé <c>importEmail: false</c>.
    /// </summary>
    public sealed class ProviderEmailImportTests
    {
        private static readonly Regex Call = new Regex(
            @"\.\s*(?<name>(?:Link|Authenticate)(?:Apple|Google)Async)\s*(?:<[^>()]*>\s*)?\(",
            RegexOptions.CultureInvariant);

        private static readonly Regex NoImport = new Regex(@"(?<![\w.])importEmail\s*:\s*false\b", RegexOptions.CultureInvariant);

        private static readonly Regex UsesNakama = new Regex(
            @"^\s*using\s+(?:static\s+)?(?:\w+\s*=\s*)?Nakama\b|(?<![\w.])Nakama\.[A-Z]",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        [Test]
        public void EveryProviderCallOfTheGameRefusesTheEmailImport()
        {
            string game = GameFolder();
            var checkedCalls = new List<string>();
            var violations = new List<string>();
            foreach (string file in Directory.EnumerateFiles(game, "*.cs", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
            {
                string relative = file.Substring(game.Length).Replace('\\', '/');
                if (relative.Split('/').Contains("Tests"))
                {
                    continue;
                }

                string source = File.ReadAllText(file);
                if (!UsesNakama.IsMatch(StripComments(source)))
                {
                    continue;
                }

                foreach (ProviderCall call in Calls(source))
                {
                    string where = relative + ":" + call.Line + " " + call.Name;
                    checkedCalls.Add(where);
                    if (!call.RefusesEmail)
                    {
                        violations.Add(where + "(" + call.Arguments + ")");
                    }
                }
            }

            Assert.IsEmpty(violations, "appel Apple ou Google sans « importEmail: false » :\n" + string.Join("\n", violations));
            // Le test ne passe pas à vide : les deux liaisons de l'adaptateur sont bien examinées.
            foreach (string name in new[] { "LinkAppleAsync", "LinkGoogleAsync" })
            {
                Assert.IsTrue(
                    checkedCalls.Any(c => c.StartsWith("/Net/NakamaRpcTransport.Account.cs:", StringComparison.Ordinal) && c.EndsWith(" " + name, StringComparison.Ordinal)),
                    name + " de NakamaRpcTransport.Account.cs n'a pas été trouvé ; examinés :\n" + string.Join("\n", checkedCalls));
            }
        }

        [TestCase("_client.LinkAppleAsync(session, token, NoRetry, ct)", false)]
        [TestCase("_client.LinkGoogleAsync(session, token)", false)]
        [TestCase("_client.LinkGoogleAsync(session, token, importEmail: true, retryConfiguration: NoRetry)", false)]
        [TestCase("_client.LinkGoogleAsync(session, token, false, NoRetry, ct)", false)]
        [TestCase("_client.AuthenticateAppleAsync(token, null, true, null, NoRetry, ct)", false)]
        [TestCase("await client.AuthenticateGoogleAsync(token, null, true, null)", false)]
        [TestCase("_client.LinkAppleAsync(Wrap(session), Token(\"importEmail: false\"), NoRetry, ct)", false)]
        [TestCase("_client.LinkAppleAsync(session, token, importEmail: false, retryConfiguration: NoRetry, canceller: ct)", true)]
        [TestCase("_client.LinkGoogleAsync(Wrap(session, x), token, importEmail : false)", true)]
        [TestCase("_client\n    .AuthenticateGoogleAsync(\n        token, null, true, null,\n        importEmail: false)", true)]
        [TestCase("_client.AuthenticateAppleAsync(token, null, true, null, importEmail: false, NoRetry, ct)", true)]
        public void TheScannerSeesWhetherACallRefusesTheEmailImport(string source, bool refuses)
        {
            ProviderCall[] calls = Calls(source).ToArray();

            Assert.AreEqual(1, calls.Length);
            Assert.AreEqual(refuses, calls[0].RefusesEmail, calls[0].Arguments);
        }

        [TestCase("public Task<RpcReply> LinkAppleAsync(string identityToken, CancellationToken cancellationToken)")]
        [TestCase("// _client.LinkGoogleAsync(session, token)")]
        [TestCase("/// <see cref=\"IClient.LinkAppleAsync(ISession, string)\"/>")]
        [TestCase("/* _client.AuthenticateAppleAsync(token) */")]
        [TestCase("_client.LinkSteamAsync(session, token, true)")]
        public void DeclarationsCommentsAndOtherProvidersAreNotCalls(string source)
        {
            Assert.IsEmpty(Calls(source).ToArray());
        }

        private static IEnumerable<ProviderCall> Calls(string source)
        {
            string code = StripComments(source);
            foreach (System.Text.RegularExpressions.Match match in Call.Matches(code))
            {
                int open = match.Index + match.Length - 1;
                int close = MatchingParenthesis(code, open);
                string arguments = close < 0 ? code.Substring(open + 1) : code.Substring(open + 1, close - open - 1);
                yield return new ProviderCall(
                    match.Groups["name"].Value,
                    1 + code.Take(match.Index).Count(c => c == '\n'),
                    arguments,
                    NoImport.IsMatch(BlankStrings(arguments)));
            }
        }

        private static int MatchingParenthesis(string code, int open)
        {
            int depth = 0;
            for (int i = open; i < code.Length; i++)
            {
                if (code[i] == '(')
                {
                    depth++;
                }
                else if (code[i] == ')' && --depth == 0)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Remplace les commentaires par des espaces, en gardant les fins de ligne (numéros de ligne exacts).</summary>
        private static string StripComments(string source)
        {
            return Regex.Replace(
                source,
                @"""(?:\\.|[^""\\\n])*""|//[^\n]*|/\*[\s\S]*?\*/",
                m => m.Value.StartsWith("\"", StringComparison.Ordinal) ? m.Value : Regex.Replace(m.Value, @"[^\n]", " "));
        }

        private static string BlankStrings(string code)
        {
            return Regex.Replace(code, @"""(?:\\.|[^""\\\n])*""", "\"\"");
        }

        private static string GameFolder()
        {
            var starts = new[] { Path.GetDirectoryName(ThisFile()), Environment.GetEnvironmentVariable("UNBOT_ROOT"), Directory.GetCurrentDirectory() };
            foreach (string start in starts.Where(s => !string.IsNullOrEmpty(s)))
            {
                for (DirectoryInfo dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                {
                    string game = Path.Combine(dir.FullName, "client", "Assets", "Game");
                    if (File.Exists(Path.Combine(game, "Net", "NakamaRpcTransport.Account.cs")))
                    {
                        return game;
                    }
                }
            }

            throw new DirectoryNotFoundException("client/Assets/Game introuvable : lancer depuis le dépôt ou définir UNBOT_ROOT.");
        }

        private static string ThisFile([CallerFilePath] string path = "") => path;

        private readonly struct ProviderCall
        {
            public ProviderCall(string name, int line, string arguments, bool refusesEmail)
            {
                Name = name;
                Line = line;
                Arguments = arguments;
                RefusesEmail = refusesEmail;
            }

            public string Name { get; }

            public int Line { get; }

            public string Arguments { get; }

            public bool RefusesEmail { get; }
        }
    }
}
