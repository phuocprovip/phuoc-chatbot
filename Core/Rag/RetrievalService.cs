using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;
using Phuoc_AI.Core.AppContext;
using Phuoc_AI.Core.Configuration;

namespace Phuoc_AI.Core.Rag
{
    public record RetrievedChunk(string Source, string Content, double Distance);

    public interface IKnowledgeSearch
    {
        Task<List<RetrievedChunk>> SearchAsync(string query);
    }

    /// <summary>Searches the Memories table with pgvector cosine distance.</summary>
    public class RetrievalService(AppDbContext db, EmbeddingService embeddings, RagOptions options) : IKnowledgeSearch
    {
        public async Task<List<RetrievedChunk>> SearchAsync(string query)
        {
            var queryVector = await embeddings.EmbedAsync(query);

            var results = await db.Memories
                .AsNoTracking()
                .Select(m => new
                {
                    m.Source,
                    m.Content,
                    Distance = m.Embedding.CosineDistance(queryVector),
                })
                .OrderBy(x => x.Distance)
                .Take(options.TopK)
                .ToListAsync();

            return results
                .Where(r => r.Distance <= options.MaxDistance)
                .Select(r => new RetrievedChunk(r.Source, r.Content, r.Distance))
                .ToList();
        }
    }
}
