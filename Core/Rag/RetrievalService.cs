using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;
using Phuoc_AI.Core.AppContext;
using Phuoc_AI.Core.Configuration;

namespace Phuoc_AI.Core.Rag
{
    /// <summary>
    /// A retrieved chunk. Distance is the cosine distance to the query (0 = same meaning),
    /// KeywordScore the BM25 score (0 = no query word matched).
    /// </summary>
    public record RetrievedChunk(string Source, string Content, double Distance, double KeywordScore = 0);

    public interface IKnowledgeSearch
    {
        Task<List<RetrievedChunk>> SearchAsync(string query);
    }

    public enum SearchMode
    {
        /// <summary>Embeddings only: finds chunks with similar meaning.</summary>
        Vector,

        /// <summary>BM25 only: finds chunks sharing rare words with the query.</summary>
        Keyword,

        /// <summary>Both rankings merged with Reciprocal Rank Fusion.</summary>
        Hybrid,
    }

    public class RetrievalService(AppDbContext db, EmbeddingService embeddings, RagOptions options) : IKnowledgeSearch
    {
        // RRF constant from the original paper (Cormack et al., 2009). Larger = flatter weighting across ranks.
        private const int RrfK = 60;

        /// <summary>What the chat uses: the configured mode, TopK results, weak matches dropped.</summary>
        public async Task<List<RetrievedChunk>> SearchAsync(string query)
        {
            var ranked = await RankAsync(query, options.SearchMode);
            return ranked
                .Where(c => options.SearchMode switch
                {
                    SearchMode.Vector => c.Distance <= options.MaxDistance,
                    SearchMode.Keyword => c.KeywordScore > 0,
                    // A keyword hit (e.g. an exact name) is kept even when its meaning looks far away.
                    _ => c.Distance <= options.MaxDistance || c.KeywordScore > 0,
                })
                .Take(options.TopK)
                .ToList();
        }

        /// <summary>Every chunk, best first, ranked by <paramref name="mode"/>.</summary>
        public async Task<List<RetrievedChunk>> RankAsync(string query, SearchMode mode)
        {
            var queryVector = await embeddings.EmbedAsync(query);

            // The knowledge base is small, so load every chunk with its distance and score keywords in memory.
            var rows = await db.Memories
                .AsNoTracking()
                .Select(m => new { m.Source, m.Content, Distance = m.Embedding.CosineDistance(queryVector) })
                .ToListAsync();

            var keywordScores = new Bm25(rows.Select(r => r.Content)).Score(query);
            var chunks = rows.Select((r, i) => new RetrievedChunk(r.Source, r.Content, r.Distance, keywordScores[i])).ToList();

            var byVector = chunks.OrderBy(c => c.Distance).ToList();
            var byKeyword = chunks.Where(c => c.KeywordScore > 0).OrderByDescending(c => c.KeywordScore).ToList();

            return mode switch
            {
                SearchMode.Vector => byVector,
                SearchMode.Keyword => byKeyword,
                _ => ReciprocalRankFusion(byVector, byKeyword),
            };
        }

        /// <summary>
        /// Merges rankings by position, not by score: each list gives a chunk 1 / (60 + rank).
        /// Cosine distances and BM25 scores are on different scales, so ranks are the fair way to combine them.
        /// A chunk near the top of both lists wins; a chunk at #1 in either list still ranks high.
        /// </summary>
        private static List<RetrievedChunk> ReciprocalRankFusion(params List<RetrievedChunk>[] rankings)
        {
            var scores = new Dictionary<RetrievedChunk, double>(ReferenceEqualityComparer.Instance);
            foreach (var ranking in rankings)
            {
                for (var rank = 0; rank < ranking.Count; rank++)
                    scores[ranking[rank]] = scores.GetValueOrDefault(ranking[rank]) + 1.0 / (RrfK + rank + 1);
            }
            return scores.OrderByDescending(s => s.Value).Select(s => s.Key).ToList();
        }
    }
}
