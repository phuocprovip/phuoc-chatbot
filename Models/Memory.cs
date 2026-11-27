using Pgvector;

namespace Phuoc_AI.Models
{
    public class Memory
    {
        public Guid Id { get; set; }

        /// <summary>Topic of the chunk, taken from the knowledge file name (e.g. "career").</summary>
        public string Category { get; set; } = "";

        /// <summary>Text that was embedded: heading path + section text.</summary>
        public string Content { get; set; } = "";

        public Vector Embedding { get; set; } = null!;

        /// <summary>Knowledge file the chunk came from, relative to the knowledge folder.</summary>
        public string Source { get; set; } = "";

        /// <summary>Position of the chunk within its source file.</summary>
        public int ChunkIndex { get; set; }

        /// <summary>SHA-256 of Content, used to skip re-embedding unchanged chunks.</summary>
        public string ContentHash { get; set; } = "";

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
