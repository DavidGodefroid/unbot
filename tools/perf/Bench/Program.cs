using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using Game.AR.Occupancy;
using Game.AR.World;
using Game.Core.Balance;

namespace Game.Perf
{
    /// <summary>
    /// Banc de mesure hors Unity (issue #16). Usage :
    /// <c>dotnet run -c Release --project tools/perf/Bench -- [--quick] [--only texte] [--out fichier.md]</c>.
    /// Les résultats sortent en Markdown sur la sortie standard (et dans le fichier de <c>--out</c>),
    /// la progression sur la sortie d'erreur.
    /// </summary>
    internal static class Program
    {
        static int Main(string[] args)
        {
            double scale = 1.0;
            string only = null;
            string output = null;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--quick":
                        scale = 0.2;
                        break;
                    case "--only" when i + 1 < args.Length:
                        only = args[++i];
                        break;
                    case "--out" when i + 1 < args.Length:
                        output = args[++i];
                        break;
                    default:
                        Console.Error.WriteLine("Usage : dotnet run -c Release --project tools/perf/Bench -- [--quick] [--only texte] [--out fichier.md]");
                        return 64;
                }
            }

            string unoptimized = Unoptimized();
            if (unoptimized != null)
            {
                Console.Error.WriteLine($"ÉCHEC : {unoptimized} n'est pas optimisé. Lancer avec « -c Release ».");
                return 2;
            }

            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            BalanceConfig config = BalanceLoader.LoadFromDirectory(Path.Combine(Root(), "balance"));
            var bench = new Bench(scale);
            Scene[] scenes = { Scene.Room(), Scene.Hall(), Scene.Outdoor() };
            bool Wanted(string part) => only == null || part.Contains(only, StringComparison.OrdinalIgnoreCase);

            foreach (Scene scene in scenes)
            {
                Console.Error.WriteLine($"== {scene.Name}");
                OccupancyGrid gridA = null;
                if (Wanted("A") || Wanted("requêtes") || Wanted("simulation"))
                {
                    gridA = GridBench.Depth(bench, scene, "A", 8f, 0.005f, 240);
                }

                if (Wanted("B"))
                {
                    GridBench.Depth(bench, scene, "B", 5f, 0.015f, 240);
                }

                if (Wanted("C"))
                {
                    GridBench.Planes(bench, scene, 40);
                }

                if (gridA != null && (Wanted("requêtes") || Wanted("simulation")))
                {
                    ArWorldGeometry world = WorldBench.Run(bench, scene, gridA, config, 100);
                    if (Wanted("simulation"))
                    {
                        GameBench.Run(bench, scene, world, "géométrie AR scannée au niveau A", config, 900, world.PlayableArea > 100f ? 10 : 1);
                    }
                }
            }

            string report = Header(scale) + bench.Markdown();
            Console.WriteLine(report);
            if (output != null)
            {
                File.WriteAllText(output, report);
            }

            return 0;
        }

        /// <summary>Nom de la première assembly mesurée compilée sans optimisation, ou <c>null</c>.</summary>
        static string Unoptimized()
        {
            Assembly[] measured =
            {
                typeof(OccupancyGrid).Assembly,
                typeof(BalanceConfig).Assembly,
                typeof(Game.Presentation.HudModel).Assembly,
                typeof(Program).Assembly,
            };
            foreach (Assembly assembly in measured)
            {
                var debuggable = assembly.GetCustomAttribute<DebuggableAttribute>();
                if (debuggable != null && debuggable.IsJITOptimizerDisabled)
                {
                    return assembly.GetName().Name;
                }
            }

            return null;
        }

        static string Root()
        {
            foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                for (string dir = start; dir != null; dir = Path.GetDirectoryName(dir))
                {
                    if (Directory.Exists(Path.Combine(dir, "balance")) && Directory.Exists(Path.Combine(dir, "client")))
                    {
                        return dir;
                    }
                }
            }

            throw new DirectoryNotFoundException("balance/ introuvable : lancer depuis le dépôt.");
        }

        static string Header(double scale)
        {
            string cpu = "inconnu";
            try
            {
                string line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
                cpu = line != null ? line.Substring(line.IndexOf(':') + 1).Trim() : cpu;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            string load = "inconnue";
            try
            {
                load = string.Join(" ", File.ReadAllText("/proc/loadavg").Split(' ').Take(3));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return "## Machine\n\n"
                + $"- Processeur : {cpu}, {Environment.ProcessorCount} cœurs logiques, {RuntimeInformation.ProcessArchitecture}\n"
                + $"- Système : {RuntimeInformation.OSDescription}\n"
                + $"- .NET : {RuntimeInformation.FrameworkDescription}, ramasse-miettes {(GCSettings.IsServerGC ? "serveur" : "poste de travail")}, compilation complète au premier appel, sans PGO dynamique\n"
                + $"- Charge de la machine au départ (1, 5, 15 min) : {load}\n"
                + $"- Échantillons : {(scale < 1 ? "passage rapide (--quick)" : "passage complet")}, un fil, Release, meilleur temps de 3 passages par échantillon (p95 et maximum du pire passage seul à côté)\n";
        }
    }
}
