using Phuoc_AI.Core.Chat;
using Phuoc_AI.Core.Rag;

namespace Phuoc_AI.Core.Evals
{
    /// <summary>
    /// Scores retrieval only, for every search mode side by side. No answers are generated, so it's fast and
    /// cheap: one query rewrite per case, then each mode ranks the same query.
    ///
    /// Metrics, per mode:
    ///   - Hit@K: the share of cases where EVERY expected section is in the top K (what the chat actually gets).
    ///   - MRR (mean reciprocal rank): the average of 1 / rank of each expected section. 1.0 = always ranked first,
    ///     0.5 = second on average. It shows progress even when a section is still just outside the top K.
    /// </summary>
    public class RetrievalEval(ChatService chat, RetrievalService retrieval, int topK)
    {
        private static readonly SearchMode[] Modes = [SearchMode.Vector, SearchMode.Keyword, SearchMode.Hybrid];

        public async Task<int> RunAsync(List<EvalCase> cases)
        {
            var withSources = cases.Where(c => c.ExpectSources is { Count: > 0 }).ToList();
            Console.WriteLine($"Retrieval eval: {withSources.Count} case(s), top {topK}. Cells show the rank of each expected section (- = not found).\n");
            Console.WriteLine($"{"case",-22} {"vector",-8} {"keyword",-8} {"hybrid",-8} search query");

            var hits = Modes.ToDictionary(m => m, _ => 0);
            var reciprocalRanks = Modes.ToDictionary(m => m, _ => new List<double>());

            foreach (var c in withSources)
            {
                var query = await chat.RewriteQueryAsync(c.Question, c.History ?? []);
                var cells = new List<string>();

                foreach (var mode in Modes)
                {
                    var ranked = await retrieval.RankAsync(query, mode);
                    var ranks = c.ExpectSources!
                        .Select(expected => ranked.FindIndex(chunk => EvalRunner.Matches(chunk, expected)) + 1) // 0 = not found
                        .ToList();

                    if (ranks.All(r => r > 0 && r <= topK)) hits[mode]++;
                    reciprocalRanks[mode].AddRange(ranks.Select(r => r > 0 ? 1.0 / r : 0));

                    var cell = string.Join(",", ranks.Select(r => r > 0 ? r.ToString() : "-"));
                    cells.Add(ranks.All(r => r > 0 && r <= topK) ? cell : cell + "!");
                }

                Console.WriteLine($"{c.Id,-22} {cells[0],-8} {cells[1],-8} {cells[2],-8} {query}");
            }

            Console.WriteLine($"\n{"mode",-8} {"Hit@" + topK,-14} MRR");
            foreach (var mode in Modes)
            {
                var hit = $"{hits[mode]}/{withSources.Count} ({100.0 * hits[mode] / Math.Max(1, withSources.Count):0}%)";
                Console.WriteLine($"{mode,-8} {hit,-14} {reciprocalRanks[mode].DefaultIfEmpty().Average():0.000}");
            }
            Console.WriteLine("\n! = an expected section is outside the top " + topK + ", so the chat would not see it.");
            return 0;
        }
    }
}
