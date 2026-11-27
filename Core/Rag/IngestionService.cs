using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Phuoc_AI.Core.AppContext;
using Phuoc_AI.Models;

namespace Phuoc_AI.Core.Rag
{
    /// <summary>What ingesting one file would do (plan) or did (result).</summary>
    public record FileSync(string Source, int Sections, int ToEmbed, int Unchanged, int ToRemove);

    /// <summary>Compares the knowledge folder with the database without changing anything.</summary>
    public record IngestPlan(string Folder, List<FileSync> Files, int OrphanRows, int RowsInDatabase)
    {
        public int ToEmbed => Files.Sum(f => f.ToEmbed);
        public int ToRemove => Files.Sum(f => f.ToRemove) + OrphanRows;
        public bool UpToDate => ToEmbed == 0 && ToRemove == 0;
    }

    public record IngestResult(string Folder, List<FileSync> Files, int Added, int Unchanged, int Removed, long ElapsedMs);

    public class IngestionAlreadyRunningException() : Exception("An ingestion is already running.");

    /// <summary>
    /// Syncs the Markdown files in the knowledge folder into the Memories table.
    /// Unchanged chunks are kept, new or edited chunks are embedded, and chunks whose
    /// text (or whole file) disappeared are deleted. Safe to run as often as you like.
    /// </summary>
    public class IngestionService(AppDbContext db, EmbeddingService embeddings)
    {
        // One ingestion at a time across the whole app (the console and every browser tab).
        private static readonly SemaphoreSlim RunLock = new(1, 1);

        private record Chunk(int Index, string Content, string Hash);
        private record KnowledgeFile(string Source, string Category, List<Chunk> Chunks);

        public static bool IsRunning => RunLock.CurrentCount == 0;

        public async Task<IngestPlan> PlanAsync(string folder)
        {
            folder = Path.GetFullPath(folder);
            var files = await ReadFolderAsync(folder);

            var existing = await db.Memories.AsNoTracking()
                .Select(m => new { m.Source, m.ContentHash })
                .ToListAsync();
            var bySource = existing.GroupBy(m => m.Source)
                .ToDictionary(g => g.Key, g => g.Select(m => m.ContentHash).ToList());

            var plans = new List<FileSync>();
            foreach (var file in files)
            {
                var remaining = bySource.TryGetValue(file.Source, out var hashes) ? new List<string>(hashes) : [];
                int unchanged = 0, toEmbed = 0;
                foreach (var chunk in file.Chunks)
                {
                    if (remaining.Remove(chunk.Hash)) unchanged++;
                    else toEmbed++;
                }
                plans.Add(new FileSync(file.Source, file.Chunks.Count, toEmbed, unchanged, remaining.Count));
            }

            var sources = files.Select(f => f.Source).ToHashSet();
            var orphanRows = existing.Count(m => !sources.Contains(m.Source));

            return new IngestPlan(folder, plans, orphanRows, existing.Count);
        }

        public async Task<IngestResult> IngestAsync(string folder)
        {
            if (!await RunLock.WaitAsync(0)) throw new IngestionAlreadyRunningException();
            try
            {
                return await IngestCoreAsync(Path.GetFullPath(folder));
            }
            finally
            {
                RunLock.Release();
            }
        }

        private async Task<IngestResult> IngestCoreAsync(string folder)
        {
            var stopwatch = Stopwatch.StartNew();
            var files = await ReadFolderAsync(folder);

            int added = 0, kept = 0, removed = 0;
            var results = new List<FileSync>();

            foreach (var file in files)
            {
                var existing = await db.Memories.Where(m => m.Source == file.Source).ToListAsync();
                var existingByHash = existing
                    .GroupBy(m => m.ContentHash)
                    .ToDictionary(g => g.Key, g => new Queue<Memory>(g));

                var toEmbed = new List<Chunk>();
                var fileKept = 0;

                foreach (var chunk in file.Chunks)
                {
                    if (existingByHash.TryGetValue(chunk.Hash, out var queue) && queue.Count > 0)
                    {
                        queue.Dequeue().ChunkIndex = chunk.Index;
                        fileKept++;
                    }
                    else
                    {
                        toEmbed.Add(chunk);
                    }
                }

                var stale = existingByHash.Values.SelectMany(q => q).ToList();
                db.Memories.RemoveRange(stale);

                if (toEmbed.Count > 0)
                {
                    var vectors = await embeddings.EmbedManyAsync(toEmbed.Select(c => c.Content).ToList());
                    for (var i = 0; i < toEmbed.Count; i++)
                    {
                        db.Memories.Add(new Memory
                        {
                            Id = Guid.NewGuid(),
                            Category = file.Category,
                            Content = toEmbed[i].Content,
                            ContentHash = toEmbed[i].Hash,
                            Source = file.Source,
                            ChunkIndex = toEmbed[i].Index,
                            Embedding = vectors[i],
                            CreatedAt = DateTime.UtcNow,
                        });
                    }
                }

                added += toEmbed.Count;
                kept += fileKept;
                removed += stale.Count;
                results.Add(new FileSync(file.Source, file.Chunks.Count, toEmbed.Count, fileKept, stale.Count));
            }

            // Files that were deleted from the folder.
            var sources = files.Select(f => f.Source).ToHashSet();
            var orphans = await db.Memories.Where(m => !sources.Contains(m.Source)).ToListAsync();
            db.Memories.RemoveRange(orphans);
            removed += orphans.Count;

            await db.SaveChangesAsync();
            return new IngestResult(folder, results, added, kept, removed, stopwatch.ElapsedMilliseconds);
        }

        private static async Task<List<KnowledgeFile>> ReadFolderAsync(string folder)
        {
            if (!Directory.Exists(folder))
                throw new DirectoryNotFoundException($"Knowledge folder not found: {folder}");

            var paths = Directory.GetFiles(folder, "*.md", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).Equals("README.md", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

            var files = new List<KnowledgeFile>();
            foreach (var path in paths)
            {
                var chunks = MarkdownChunker.Chunk(await File.ReadAllTextAsync(path))
                    .Select((content, index) => new Chunk(index, content, Hash(content)))
                    .ToList();

                files.Add(new KnowledgeFile(
                    Path.GetRelativePath(folder, path).Replace('\\', '/'),
                    Path.GetFileNameWithoutExtension(path).ToLowerInvariant(),
                    chunks));
            }

            return files;
        }

        private static string Hash(string text) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
