using OpenAI.Embeddings;
using Pgvector;

namespace Phuoc_AI.Core.Rag
{
    public class EmbeddingService(EmbeddingClient client)
    {
        // Azure accepts up to 2048 inputs per request; small batches keep each call well under token limits.
        private const int BatchSize = 64;

        public async Task<Vector> EmbedAsync(string text)
        {
            var result = await client.GenerateEmbeddingAsync(text);
            return new Vector(result.Value.ToFloats().ToArray());
        }

        public async Task<List<Vector>> EmbedManyAsync(IReadOnlyList<string> texts)
        {
            var vectors = new List<Vector>(texts.Count);

            foreach (var batch in texts.Chunk(BatchSize))
            {
                var result = await client.GenerateEmbeddingsAsync(batch);
                vectors.AddRange(result.Value
                    .OrderBy(e => e.Index)
                    .Select(e => new Vector(e.ToFloats().ToArray())));
            }

            return vectors;
        }
    }
}
