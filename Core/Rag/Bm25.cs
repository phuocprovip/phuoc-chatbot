using System.Globalization;
using System.Text;

namespace Phuoc_AI.Core.Rag
{
    /// <summary>
    /// BM25 keyword scoring, the classic ranking behind search engines like Lucene and Elasticsearch.
    /// It complements vector search: embeddings match meaning, BM25 matches exact words (names, product names).
    ///
    /// score(query, doc) = sum over query terms t of  idf(t) * tf * (k1 + 1) / (tf + k1 * (1 - b + b * docLength / avgDocLength))
    ///   - tf  = how often t appears in the doc (more is better, but with diminishing returns via k1)
    ///   - idf = how rare t is across all docs. A word in every chunk (like "Phuoc") scores almost 0,
    ///           a word in one chunk (like "IdeaLogic" or "Khá") scores high.
    ///   - b   = how much long docs are penalized.
    ///
    /// The whole corpus is scored in memory, which is fine for a few hundred chunks.
    /// With a large corpus you'd use a search index instead (e.g. Postgres full-text search).
    /// </summary>
    public class Bm25
    {
        private const double K1 = 1.2;
        private const double B = 0.75;

        private static readonly HashSet<string> StopWords =
        [
            "a", "an", "and", "are", "as", "at", "be", "by", "do", "does", "did", "for", "from", "has", "have",
            "how", "in", "is", "it", "its", "of", "on", "or", "that", "the", "their", "them", "they", "this",
            "to", "was", "what", "when", "where", "which", "who", "whom", "why", "with", "you", "your", "about",
        ];

        private readonly List<List<string>> docs;
        private readonly Dictionary<string, int> docFrequency = [];
        private readonly double avgLength;

        public Bm25(IEnumerable<string> documents)
        {
            docs = documents.Select(Tokenize).ToList();
            avgLength = docs.Count == 0 ? 0 : docs.Average(d => d.Count);
            foreach (var term in docs.SelectMany(d => d.Distinct()))
                docFrequency[term] = docFrequency.GetValueOrDefault(term) + 1;
        }

        /// <summary>One score per document, in the order the documents were given (0 = no query word matched).</summary>
        public double[] Score(string query)
        {
            var terms = Tokenize(query).Distinct().ToList();
            var scores = new double[docs.Count];

            for (var i = 0; i < docs.Count; i++)
            {
                var doc = docs[i];
                foreach (var term in terms)
                {
                    var tf = doc.Count(t => t == term);
                    if (tf == 0) continue;

                    var n = docFrequency[term];
                    var idf = Math.Log(1 + (docs.Count - n + 0.5) / (n + 0.5));
                    scores[i] += idf * tf * (K1 + 1) / (tf + K1 * (1 - B + B * doc.Count / avgLength));
                }
            }
            return scores;
        }

        /// <summary>
        /// Lowercase, strip Vietnamese accents ("Khá" -> "kha", "đ" -> "d") so names match however they're typed,
        /// split on anything that isn't a letter or digit, drop stop words, and trim a plural/verb "s" ("works" -> "work").
        /// </summary>
        public static List<string> Tokenize(string text)
        {
            var folded = new StringBuilder();
            foreach (var c in text.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) folded.Append(c);
            }

            var tokens = new List<string>();
            var word = new StringBuilder();
            foreach (var c in folded.ToString() + " ")
            {
                if (char.IsLetterOrDigit(c)) { word.Append(c); continue; }
                if (word.Length > 1)
                {
                    var token = word.ToString();
                    if (!StopWords.Contains(token)) tokens.Add(Stem(token));
                }
                word.Clear();
            }
            return tokens;
        }

        /// <summary>
        /// A very rough stemmer: "works" / "worked" / "working" -> "work". It's wrong sometimes ("based" -> "bas"),
        /// but queries and notes are stemmed the same way, so they still match. Real engines use Porter/Snowball.
        /// </summary>
        private static string Stem(string token)
        {
            if (token.Length > 5 && token.EndsWith("ing")) return token[..^3];
            if (token.Length > 4 && token.EndsWith("ed")) return token[..^2];
            if (token.Length > 3 && token.EndsWith('s') && !token.EndsWith("ss")) return token[..^1];
            return token;
        }
    }
}
