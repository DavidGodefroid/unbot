using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Game.Perf
{
    /// <summary>Résultat d'une mesure : durées par appel en millisecondes, octets alloués par appel.</summary>
    internal sealed class Result
    {
        /// <param name="passes">Temps de chaque passage pris seul, même ordre d'échantillons ;
        /// <c>null</c> si les échantillons viennent d'un seul passage.</param>
        public Result(string group, string name, double[] milliseconds, long[] bytes, string note, double[][] passes = null)
        {
            Group = group;
            Name = name;
            double singleP95 = 0, singleMax = 0;
            foreach (double[] pass in passes ?? new[] { milliseconds })
            {
                double[] sorted = (double[])pass.Clone();
                Array.Sort(sorted);
                singleP95 = Math.Max(singleP95, Percentile(sorted, 0.95));
                singleMax = Math.Max(singleMax, sorted[sorted.Length - 1]);
            }

            SingleP95 = singleP95;
            SingleMax = singleMax;
            Array.Sort(milliseconds);
            Samples = milliseconds.Length;
            Median = Percentile(milliseconds, 0.5);
            P95 = Percentile(milliseconds, 0.95);
            Max = milliseconds[milliseconds.Length - 1];
            Array.Sort(bytes);
            MedianBytes = bytes[bytes.Length / 2];
            MaxBytes = bytes[bytes.Length - 1];
            Note = note;
        }

        public string Group { get; }

        public string Name { get; }

        public int Samples { get; }

        public double Median { get; }

        public double P95 { get; }

        public double Max { get; }

        /// <summary>p95 du pire passage pris seul (sans le meilleur temps par échantillon) : ce que
        /// verrait une seule mesure, bruit de la machine compris.</summary>
        public double SingleP95 { get; }

        /// <summary>Maximum du pire passage pris seul.</summary>
        public double SingleMax { get; }

        public long MedianBytes { get; }

        public long MaxBytes { get; }

        public string Note { get; set; }

        /// <summary>Plus petite valeur dont au moins <paramref name="share"/> des mesures sont
        /// inférieures ou égales (rang le plus proche) : pas d'interpolation.</summary>
        static double Percentile(double[] sorted, double share)
        {
            int rank = (int)Math.Ceiling(share * sorted.Length);
            return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
        }
    }

    /// <summary>
    /// Banc maison : <see cref="Stopwatch"/>, échauffement, répétitions. Chaque échantillon est UN
    /// appel de l'action (une image, un pas, une requête groupée), joué à l'identique à chaque
    /// passage, et garde son meilleur temps : la médiane, le p95 et le maximum portent sur ces
    /// appels, ce qui garde la variation d'une image à l'autre et retire l'essentiel du bruit. Ce
    /// minimum rend le p95 et le maximum optimistes : le p95 et le maximum du pire passage pris
    /// seul sont donc publiés à côté (<see cref="Result.SingleP95"/>, <see cref="Result.SingleMax"/>). Les
    /// octets sont ceux alloués par le thread appelant pendant l'appel
    /// (<see cref="GC.GetAllocatedBytesForCurrentThread"/>).
    /// </summary>
    internal sealed class Bench
    {
        readonly List<Result> _results = new List<Result>();

        public Bench(double scale)
        {
            Scale = scale;
        }

        /// <summary>Facteur appliqué au nombre d'échantillons (0,2 pour un passage rapide).</summary>
        public double Scale { get; }

        /// <summary>Nombre de passages : chaque échantillon garde le plus petit temps (et le plus
        /// petit nombre d'octets) de ses passages. La machine de mesure est partagée : un passage
        /// isolé mêle au coût du code les pauses imposées par les autres processus.</summary>
        public int Passes { get; set; } = 3;

        /// <summary>Mesure <paramref name="action"/>, appelée avec le numéro d'échantillon.</summary>
        public Result Run(string group, string name, int samples, Action<int> action, int warmup = -1, string note = null, Action<int> reset = null)
        {
            return Measure(group, new[] { name }, samples, new[] { action }, warmup, note, reset)[0];
        }

        /// <summary>Mesure séparément deux temps d'un même échantillon (par exemple le travail
        /// d'un thread de fond, puis la publication sur le thread principal).</summary>
        public Result[] RunPair(string group, string first, string second, int samples, Action<int> a, Action<int> b, int warmup = -1, string note = null, Action<int> reset = null)
        {
            return Measure(group, new[] { first, second }, samples, new[] { a, b }, warmup, note, reset);
        }

        /// <summary>Ajoute des échantillons mesurés par l'appelant (boucle qui ne garde que certains pas).</summary>
        public Result Record(string group, string name, double[] milliseconds, long[] bytes, string note, double[][] passes = null)
        {
            return Add(new Result(group, name, milliseconds, bytes, note, passes));
        }

        /// <summary>
        /// <see cref="Passes"/> passages ; avant chacun, <paramref name="reset"/> (numéro du passage)
        /// remet l'état de départ, puis les <paramref name="warmup"/> premiers appels ne sont pas
        /// comptés. Échantillon i : les parties sont appelées dans l'ordre avec warmup + i.
        /// </summary>
        Result[] Measure(string group, string[] names, int samples, Action<int>[] parts, int warmup, string note, Action<int> reset)
        {
            samples = Math.Max(5, (int)(samples * Scale));
            warmup = warmup < 0 ? Math.Max(3, samples / 5) : warmup;
            var times = new double[parts.Length][];
            var bytes = new long[parts.Length][];
            var passes = new double[parts.Length][][];
            for (int k = 0; k < parts.Length; k++)
            {
                passes[k] = new double[Passes][];
                for (int pass = 0; pass < Passes; pass++)
                {
                    passes[k][pass] = new double[samples];
                }

                times[k] = new double[samples];
                bytes[k] = new long[samples];
                Array.Fill(times[k], double.MaxValue);
                Array.Fill(bytes[k], long.MaxValue);
            }

            _ = GC.GetAllocatedBytesForCurrentThread();
            var watch = new Stopwatch();
            for (int pass = 0; pass < Passes; pass++)
            {
                reset?.Invoke(pass);
                for (int i = 0; i < warmup; i++)
                {
                    foreach (Action<int> part in parts)
                    {
                        part(i);
                    }
                }

                for (int i = 0; i < samples; i++)
                {
                    for (int k = 0; k < parts.Length; k++)
                    {
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        watch.Restart();
                        parts[k](warmup + i);
                        watch.Stop();
                        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                        passes[k][pass][i] = watch.Elapsed.TotalMilliseconds;
                        times[k][i] = Math.Min(times[k][i], watch.Elapsed.TotalMilliseconds);
                        bytes[k][i] = Math.Min(bytes[k][i], allocated);
                    }
                }
            }

            var results = new Result[parts.Length];
            for (int k = 0; k < parts.Length; k++)
            {
                results[k] = Add(new Result(group, names[k], times[k], bytes[k], k == 0 ? note : null, passes[k]));
            }

            return results;
        }

        Result Add(Result result)
        {
            _results.Add(result);
            Console.Error.WriteLine($"  {result.Group} | {result.Name} : médiane {Ms(result.Median)} ms, p95 {Ms(result.P95)}, max {Ms(result.Max)} (pire passage seul : p95 {Ms(result.SingleP95)}, max {Ms(result.SingleMax)}), {result.MedianBytes} o");
            return result;
        }

        public static string Ms(double value) => value.ToString(value < 0.1 ? "0.000" : value < 10 ? "0.00" : "0.0", CultureInfo.InvariantCulture);

        /// <summary>Tableau Markdown des résultats, groupe par groupe.</summary>
        public string Markdown()
        {
            var text = new StringBuilder();
            foreach (IGrouping<string, Result> group in _results.GroupBy(r => r.Group))
            {
                text.AppendLine().AppendLine("### " + group.Key).AppendLine();
                text.AppendLine("| Mesure | Échantillons | Médiane (ms) | p95 (ms) | Max (ms) | p95, pire passage seul (ms) | Max, pire passage seul (ms) | Octets alloués (médiane / max) | Remarque |");
                text.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---|");
                foreach (Result r in group)
                {
                    text.AppendLine($"| {r.Name} | {r.Samples} | {Ms(r.Median)} | {Ms(r.P95)} | {Ms(r.Max)} | {Ms(r.SingleP95)} | {Ms(r.SingleMax)} | {r.MedianBytes} / {r.MaxBytes} | {r.Note} |");
                }
            }

            return text.ToString();
        }
    }
}
