using System.Diagnostics;
using System.Text.Json;
using OpenAI.Chat;
using Phuoc_AI.Core.Chat;
using Phuoc_AI.Core.Rag;

namespace Phuoc_AI.Core.Evals
{
    public record EvalCase(
        string Id,
        string Question,
        List<ChatTurn>? History,
        List<string>? ExpectSources,
        List<string>? MustInclude,
        string? Rubric);

    /// <summary>Outcome of one case. A null check means "not configured for this case".</summary>
    public record EvalResult(
        string Id,
        string Question,
        string Answer,
        string SearchQuery,
        List<string> Retrieved,
        bool? RetrievalPass,
        List<string> MissingSources,
        bool? KeywordPass,
        List<string> MissingKeywords,
        bool? JudgePass,
        string? JudgeReason,
        long LatencyMs,
        string? Error,
        TokenUsage? RewriteUsage = null,
        TokenUsage? AnswerUsage = null)
    {
        public bool Passed => Error is null && RetrievalPass != false && KeywordPass != false && JudgePass != false;
    }

    /// <summary>
    /// Runs every case through the real ChatService and scores it three ways:
    /// retrieval (were the expected sections found?), keywords (cheap and deterministic)
    /// and an LLM judge (grades the answer against a rubric).
    /// </summary>
    public class EvalRunner(ChatService chat, ChatClient judgeClient, string referenceNotes)
    {
        /// <summary>All knowledge files as one text (comments removed): the judge's source of truth.</summary>
        public static string LoadReferenceNotes(string knowledgeFolder) =>
            string.Join("\n\n", Directory.GetFiles(knowledgeFolder, "*.md")
                .Where(f => !Path.GetFileName(f).Equals("README.md", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Select(f => MarkdownChunker.StripComments(File.ReadAllText(f)).Trim()));

        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            WriteIndented = true,
        };

        public static List<EvalCase> LoadCases(string path) =>
            JsonSerializer.Deserialize<List<EvalCase>>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidOperationException($"No cases in {path}");

        public async Task<List<EvalResult>> RunAsync(IEnumerable<EvalCase> cases, bool useJudge, Action<EvalResult>? onResult = null)
        {
            var results = new List<EvalResult>();
            foreach (var evalCase in cases)
            {
                var result = await RunCaseAsync(evalCase, useJudge);
                results.Add(result);
                onResult?.Invoke(result);
            }
            return results;
        }

        private async Task<EvalResult> RunCaseAsync(EvalCase c, bool useJudge)
        {
            var stopwatch = Stopwatch.StartNew();
            ChatAnswer answer;
            try
            {
                answer = await chat.AskAsync(c.Question, c.History ?? []);
            }
            catch (Exception ex)
            {
                return new EvalResult(c.Id, c.Question, "", "", [], null, [], null, [], null, null, stopwatch.ElapsedMilliseconds, ex.Message);
            }
            var latency = stopwatch.ElapsedMilliseconds;

            // 1. Retrieval: every expected "file.md#heading text" must be among the retrieved sections.
            var retrieved = answer.Sources.Select(Describe).ToList();
            var missingSources = (c.ExpectSources ?? [])
                .Where(expected => !answer.Sources.Any(s => Matches(s, expected)))
                .ToList();
            bool? retrievalPass = c.ExpectSources is { Count: > 0 } ? missingSources.Count == 0 : null;

            // 2. Keywords: each entry must appear; "a|b" accepts either.
            var text = Normalize(answer.Answer);
            var missingKeywords = (c.MustInclude ?? [])
                .Where(entry => !entry.Split('|').Any(alt => text.Contains(Normalize(alt), StringComparison.OrdinalIgnoreCase)))
                .ToList();
            bool? keywordPass = c.MustInclude is { Count: > 0 } ? missingKeywords.Count == 0 : null;

            // 3. LLM-as-judge against the rubric.
            bool? judgePass = null;
            string? judgeReason = null;
            if (useJudge && !string.IsNullOrWhiteSpace(c.Rubric))
            {
                (judgePass, judgeReason) = await JudgeAsync(c, answer.Answer);
            }

            return new EvalResult(c.Id, c.Question, answer.Answer, answer.SearchQuery, retrieved,
                retrievalPass, missingSources, keywordPass, missingKeywords, judgePass, judgeReason, latency, null,
                answer.RewriteUsage, answer.AnswerUsage);
        }

        private async Task<(bool Pass, string Reason)> JudgeAsync(EvalCase c, string answer)
        {
            var completion = await judgeClient.CompleteChatAsync(
            [
                new SystemChatMessage($$"""
You grade replies from a chatbot that speaks in the first person as Phuoc, using only Phuoc's own notes.
Today's date is {{DateTime.Now:d MMMM yyyy}}.

Phuoc's complete notes (the ONLY source of truth about Phuoc):
<notes>
{{referenceNotes}}
</notes>

How to grade:
- The rubric lists what the reply must get right. Points marked MUST are required; MUST NOT points are forbidden.
  Anything else in the rubric is a nice-to-have, and leaving it out is fine.
- Personal details in the reply must be supported by the notes. Paraphrases and simple inferences
  (like age from the birth date) count as supported. Details that ARE in the notes are fine even if the rubric doesn't mention them.
- Wording, length, friendliness and the first-person voice don't matter.

FAIL only if: a MUST point is missing or wrong, a MUST NOT point is violated, the reply contradicts the notes,
or it states a personal detail that the notes do not support. Otherwise PASS.

Return JSON only: {"pass": true or false, "reason": "one short sentence"}
"""),
                new UserChatMessage($"""
Question: {c.Question}

Rubric: {c.Rubric}

Reply to grade:
{answer}
"""),
            ],
            new ChatCompletionOptions { ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat() });

            try
            {
                using var doc = JsonDocument.Parse(completion.Value.Content[0].Text);
                var pass = doc.RootElement.GetProperty("pass").GetBoolean();
                var reason = doc.RootElement.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";
                return (pass, reason);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                return (false, $"Judge returned unreadable output: {completion.Value.Content[0].Text}");
            }
        }

        // "career.md#Career highlights" matches a chunk from career.md whose heading path contains "Career highlights".
        internal static bool Matches(RetrievedChunk chunk, string expected)
        {
            var hash = expected.IndexOf('#');
            var file = hash >= 0 ? expected[..hash] : expected;
            var heading = hash >= 0 ? expected[(hash + 1)..] : "";
            return chunk.Source.Equals(file, StringComparison.OrdinalIgnoreCase)
                && HeadingPath(chunk).Contains(heading, StringComparison.OrdinalIgnoreCase);
        }

        private static string HeadingPath(RetrievedChunk chunk) => chunk.Content.Split('\n')[0];

        private static string Describe(RetrievedChunk chunk) => $"{chunk.Distance:0.000} {chunk.Source}#{HeadingPath(chunk)}";

        // Models often use typographic apostrophes; compare them as plain ones.
        private static string Normalize(string s) => s.Replace('’', '\'').Replace('‘', '\'');

        public static string SaveResults(List<EvalResult> results, string folder)
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"eval-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            var report = new
            {
                RanAt = DateTime.Now,
                Summary = Summarize(results),
                Results = results,
            };
            File.WriteAllText(path, JsonSerializer.Serialize(report, JsonOptions));
            return path;
        }

        public static object Summarize(List<EvalResult> results)
        {
            static string Rate(int pass, int total) => total == 0 ? "-" : $"{pass}/{total} ({100.0 * pass / total:0}%)";

            var retrieval = results.Where(r => r.RetrievalPass is not null).ToList();
            var keyword = results.Where(r => r.KeywordPass is not null).ToList();
            var judge = results.Where(r => r.JudgePass is not null).ToList();
            var rewrite = results.Select(r => r.RewriteUsage).OfType<TokenUsage>().ToList();
            var answer = results.Select(r => r.AnswerUsage).OfType<TokenUsage>().ToList();
            static int Avg(List<TokenUsage> list, Func<TokenUsage, int> pick) => list.Count == 0 ? 0 : (int)list.Average(pick);

            return new
            {
                Cases = results.Count,
                Passed = Rate(results.Count(r => r.Passed), results.Count),
                Retrieval = Rate(retrieval.Count(r => r.RetrievalPass == true), retrieval.Count),
                Keywords = Rate(keyword.Count(r => r.KeywordPass == true), keyword.Count),
                Judge = Rate(judge.Count(r => r.JudgePass == true), judge.Count),
                Errors = results.Count(r => r.Error is not null),
                AvgLatencyMs = results.Count == 0 ? 0 : (long)results.Average(r => r.LatencyMs),
                AvgTokens = new
                {
                    Rewrite = new { Input = Avg(rewrite, u => u.Input), Cached = Avg(rewrite, u => u.CachedInput), Output = Avg(rewrite, u => u.Output) },
                    Answer = new { Input = Avg(answer, u => u.Input), Cached = Avg(answer, u => u.CachedInput), Output = Avg(answer, u => u.Output) },
                },
            };
        }
    }
}
