using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;

namespace Game.Presentation.Tests
{
    /// <summary>
    /// Aucun texte en dur dans les vues : tout littéral (chaîne, chaîne verbatim, interpolée ou brute,
    /// caractère) qui contient une lettre y est refusé, où qu'il soit (affectation, constante,
    /// ternaire, concaténation, argument nommé ou non, aide de la vue), commentaires exceptés.
    /// Les vues sont les fichiers qui construisent l'interface en UI Toolkit (espace de noms <c>UIElements</c>) et tout
    /// le cœur pur de la présentation, qui fournit leurs clés. Liste blanche courte, chaque entrée
    /// justifiée ; un message d'exception (ligne qui construit une <c>…Exception(</c>) s'adresse au
    /// développeur et n'est pas affiché.
    /// </summary>
    public sealed class HardcodedTextTests
    {
        /// <summary>Fichiers dont les littéraux ne sont pas des textes de l'interface.</summary>
        private static readonly Dictionary<string, string> AllowedFiles = new Dictionary<string, string>
        {
            ["TextKey.cs"] = "les clés elles-mêmes",
            ["FrenchTexts.cs"] = "table de traduction",
            ["EnglishTexts.cs"] = "table de traduction",
            ["Credits.cs"] = "noms propres et licences de l'écran Licences, qui ne se traduisent pas",
            ["PlayerSettings.cs"] = "format de stockage des réglages (PlayerPrefs), jamais affiché",
        };

        /// <summary>Littéraux permis dans un fichier donné.</summary>
        private static readonly Dictionary<(string File, string Literal), string> AllowedLiterals = new Dictionary<(string, string), string>
        {
            [("TextTable.cs", "French")] = "nom de SystemLanguage lu, jamais affiché",
            [("TextTable.cs", "fr")] = "code de culture lu, jamais affiché",
            [("TextTable.cs", "fr-")] = "code de culture lu, jamais affiché",
            [("TextTable.cs", "fr_")] = "code de culture lu, jamais affiché",
            [("HudView.cs", "HUD")] = "nom de l'objet de scène",
            [("AppBootstrap.cs", "World Views")] = "nom de l'objet de scène",
            [("AppBootstrap.cs", "HudPanelSettings")] = "nom de ressource",
            [("AppBootstrap.cs", "NakamaConfig")] = "nom de ressource",
        };

        /// <summary>Sources de Game.Presentation et Game.App hors tests : vues comprises, qui ne sont pas compilées ici.</summary>
        private static IEnumerable<string> Views()
        {
            string game = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile()), "..", "..", "..", ".."));
            return new[] { "Presentation", "App" }
                .SelectMany(assembly => Directory.EnumerateFiles(Path.Combine(game, assembly), "*.cs", SearchOption.AllDirectories))
                .Where(path => !path.Replace('\\', '/').Contains("/Tests/"))
                .Where(path => path.Replace('\\', '/').Contains("/Presentation/Core/") || File.ReadAllText(path).Contains(".UIElements;"));
        }

        /// <summary>Littéraux du code qui contiennent une lettre, hors commentaires, avec leur ligne.</summary>
        public static IEnumerable<(int Line, string Text)> TextLiterals(string source)
        {
            var found = new List<(int, string)>();
            Scan(source, 0, source.Length, found);
            return found.Where(f => f.Item2.Any(char.IsLetter));
        }

        [TestCase("label.text = $\"Score {score}\";")]
        [TestCase("label.text = @\"Jouer\";")]
        [TestCase("const string Play = \"Jouer\";")]
        [TestCase("label.text = ok ? \"Oui\" : \"Non\";")]
        [TestCase("label.text = string.Concat(\"Jou\", \"er\");")]
        [TestCase("label.text = (\"Jouer\");")]
        [TestCase("label.text = \"Jou\" + \"er\";")]
        [TestCase("button.tooltip = \"Jouer\";")]
        [TestCase("parent.Add(new Label(text: \"Jouer\"));")]
        [TestCase("Line(_content, \"Jouer\");")]
        [TestCase("Text(parent, \"Jouer\");")]
        [TestCase("_content.Add(Choice(\"clé.inexistante\", () => { }));")]
        [TestCase("label.text = \"\\u004A\";")]
        [TestCase("label.text = 'J' + string.Empty;")]
        [TestCase("label.text = $@\"{x}Jouer\";")]
        [TestCase("label.text = $\"{(x ? \"Oui\" : b)}\";")]
        [TestCase("label.text = \"\"\"Jouer\"\"\";")]
        public void The_scanner_finds_every_way_of_writing_a_text(string code)
        {
            CollectionAssert.IsNotEmpty(TextLiterals(code), code);
        }

        [TestCase("label.text = \"\\n\" + a + \"  \" + \"{0} / {1}\" + \"×\" + \"−\";")]
        [TestCase("// label.text = \"Jouer\";")]
        [TestCase("/* label.text = \"Jouer\"; */ x = 1;")]
        [TestCase("/// <c>\"Jouer\"</c>")]
        [TestCase("label.text = $\"{a}\\n{b}\";")]
        [TestCase("label.text = $\"{{{a}}}\";")]
        [TestCase("label.text = @\"\"\"\" + '\\n';")]
        public void Comments_and_texts_without_a_letter_are_not_texts(string code)
        {
            CollectionAssert.IsEmpty(TextLiterals(code), code);
        }

        [Test]
        public void No_view_writes_a_text_of_its_own()
        {
            var offences = new List<string>();
            int files = 0;
            foreach (string path in Views())
            {
                string file = Path.GetFileName(path);
                files++;
                if (AllowedFiles.ContainsKey(file))
                {
                    continue;
                }

                string[] lines = File.ReadAllLines(path);
                foreach ((int line, string text) in TextLiterals(File.ReadAllText(path)))
                {
                    bool exceptionMessage = lines[line - 1].Contains("Exception(");
                    if (!exceptionMessage && !AllowedLiterals.ContainsKey((file, text)))
                    {
                        offences.Add($"{file}:{line} : « {text} »");
                    }
                }
            }

            Assert.Greater(files, 15, "vues introuvables");
            CollectionAssert.IsEmpty(offences, "texte en dur : passer par une clé de TextKey");
        }

        /// <summary>Lexique minimal du C# : commentaires, caractères, chaînes de toutes formes.</summary>
        private static void Scan(string s, int start, int end, List<(int, string)> found)
        {
            int i = start;
            while (i < end)
            {
                if (At(s, i, "//"))
                {
                    i = Until(s, i, end, "\n");
                }
                else if (At(s, i, "/*"))
                {
                    i = Until(s, i + 2, end, "*/") + 2;
                }
                else if (s[i] == '\'')
                {
                    int close = i + 1;
                    while (close < end && s[close] != '\'')
                    {
                        close += s[close] == '\\' ? 2 : 1;
                    }

                    found.Add((LineOf(s, i), Unescape(s.Substring(i + 1, Math.Max(0, close - i - 1)))));
                    i = close + 1;
                }
                else if (StringStart(s, i, end, out int prefix, out bool verbatim, out bool interpolated, out bool raw))
                {
                    i = ReadString(s, i, i + prefix, end, verbatim, interpolated, raw, found);
                }
                else
                {
                    i++;
                }
            }
        }

        private static bool StringStart(string s, int i, int end, out int prefix, out bool verbatim, out bool interpolated, out bool raw)
        {
            int j = i;
            (verbatim, interpolated, raw) = (false, false, false);
            while (j < end && (s[j] == '$' || s[j] == '@'))
            {
                verbatim |= s[j] == '@';
                interpolated |= s[j] == '$';
                j++;
            }

            prefix = j - i;
            bool identifierBefore = i > 0 && (char.IsLetterOrDigit(s[i - 1]) || s[i - 1] == '_');
            if (j >= end || s[j] != '"' || (prefix > 0 && identifierBefore))
            {
                return false;
            }

            raw = !verbatim && At(s, j, "\"\"\"");
            return true;
        }

        /// <returns>Position après la chaîne.</returns>
        private static int ReadString(string s, int at, int quote, int end, bool verbatim, bool interpolated, bool raw, List<(int, string)> found)
        {
            var text = new StringBuilder();
            int quotes = 1;
            if (raw)
            {
                while (quote + quotes < end && s[quote + quotes] == '"')
                {
                    quotes++;
                }
            }

            int i = quote + quotes;
            string closing = new string('"', quotes);
            while (i < end)
            {
                if (raw ? At(s, i, closing) : s[i] == '"' && !(verbatim && At(s, i, "\"\"")))
                {
                    break;
                }

                if (verbatim && At(s, i, "\"\""))
                {
                    i += 2;
                }
                else if (!verbatim && !raw && s[i] == '\\')
                {
                    text.Append(s, i, Math.Min(2, end - i));
                    i += 2;
                }
                else if (interpolated && At(s, i, "{{"))
                {
                    i += 2;
                }
                else if (interpolated && s[i] == '{')
                {
                    // Trou : son code est relu, ses propres littéraux comptent ; il ne compte pas lui-même.
                    int close = Hole(s, i, end);
                    Scan(s, i + 1, close, found);
                    i = close + 1;
                }
                else
                {
                    text.Append(s[i]);
                    i++;
                }
            }

            found.Add((LineOf(s, at), raw || verbatim ? text.ToString() : Unescape(text.ToString())));
            return i + quotes;
        }

        private static int Hole(string s, int open, int end)
        {
            int depth = 0;
            for (int i = open; i < end; i++)
            {
                depth += s[i] == '{' ? 1 : s[i] == '}' ? -1 : 0;
                if (depth == 0)
                {
                    return i;
                }

                if (s[i] == '"')
                {
                    // Chaîne dans le trou : sautée ici, relue par Scan.
                    i = s.IndexOf('"', i + 1) < 0 ? end : s.IndexOf('"', i + 1);
                }
            }

            return end;
        }

        private static string Unescape(string text)
        {
            var result = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\\' || i + 1 >= text.Length)
                {
                    result.Append(text[i]);
                    continue;
                }

                char c = text[++i];
                if ((c == 'u' || c == 'x') && i + 4 < text.Length + 1 && int.TryParse(text.Substring(i + 1, Math.Min(4, text.Length - i - 1)), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                {
                    result.Append((char)code);
                    i += Math.Min(4, text.Length - i - 1);
                }
                else
                {
                    // \n, \t, \", \\ … : aucune lettre.
                    result.Append(c == 'n' || c == 't' || c == 'r' || c == '0' || c == 'a' || c == 'b' || c == 'f' || c == 'v' ? ' ' : c);
                }
            }

            return result.ToString();
        }

        private static bool At(string s, int i, string token) => string.CompareOrdinal(s, i, token, 0, token.Length) == 0;

        private static int Until(string s, int i, int end, string token)
        {
            int found = s.IndexOf(token, i, end - i, StringComparison.Ordinal);
            return found < 0 ? end : found;
        }

        private static int LineOf(string s, int i)
        {
            int line = 1;
            for (int k = 0; k < i; k++)
            {
                line += s[k] == '\n' ? 1 : 0;
            }

            return line;
        }

        private static string ThisFile([CallerFilePath] string path = "") => path;
    }
}
