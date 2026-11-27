using Microsoft.Extensions.Configuration;

namespace Phuoc_AI.Core.Configuration
{
    /// <summary>
    /// Loads settings from appsettings.json, then environment variables (which override it).
    /// Environment variables use "__" as the section separator, e.g. AzureOpenAI__ApiKey.
    /// </summary>
    public static class AppConfig
    {
        public static IConfiguration Load() =>
            new ConfigurationBuilder()
                // The copy next to the built app, then the project folder's copy (wins when running with `dotnet run`).
                .AddJsonFile(Path.Combine(System.AppContext.BaseDirectory, "appsettings.json"), optional: true)
                .AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json"), optional: true)
                .AddEnvironmentVariables()
                .Build();

        public static string Required(this IConfiguration config, string key) =>
            config[key] is { Length: > 0 } value
                ? value
                : throw new InvalidOperationException(
                    $"Missing setting '{key}'. Add it to appsettings.json (section:key = \"{key}\").");
    }

    public class RagOptions
    {
        public string ChatDeployment { get; init; } = "gpt-6.1-terra";
        public string EmbeddingDeployment { get; init; } = "text-embedding-3-small";

        /// <summary>How many chunks to retrieve per question.</summary>
        public int TopK { get; init; } = 8;

        /// <summary>Chunks farther than this cosine distance are ignored (0 = identical, 2 = opposite).</summary>
        public double MaxDistance { get; init; } = 0.8;

        /// <summary>Vector, Keyword (BM25) or Hybrid (both, merged with Reciprocal Rank Fusion).</summary>
        public Rag.SearchMode SearchMode { get; init; } = Rag.SearchMode.Hybrid;

        public static RagOptions From(IConfiguration config) => new()
        {
            ChatDeployment = config["AzureOpenAI:ChatDeployment"] ?? "gpt-6.1-terra",
            EmbeddingDeployment = config["AzureOpenAI:EmbeddingDeployment"] ?? "text-embedding-3-small",
            TopK = int.TryParse(config["Rag:TopK"], out var k) ? k : 8,
            MaxDistance = double.TryParse(config["Rag:MaxDistance"], System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0.8,
            SearchMode = Enum.TryParse<Rag.SearchMode>(config["Rag:SearchMode"], ignoreCase: true, out var mode) ? mode : Rag.SearchMode.Hybrid,
        };
    }
}
