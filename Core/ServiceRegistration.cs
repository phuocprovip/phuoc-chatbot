using Azure.AI.OpenAI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenAI.Chat;
using Phuoc_AI.Core.AppContext;
using Phuoc_AI.Core.Chat;
using Phuoc_AI.Core.Configuration;
using Phuoc_AI.Core.Rag;

namespace Phuoc_AI.Core
{
    public static class ServiceRegistration
    {
        /// <summary>Registers everything the console commands and the web UI share.</summary>
        public static IServiceCollection AddPhuocAi(this IServiceCollection services, IConfiguration config)
        {
            var options = RagOptions.From(config);
            services.AddSingleton(options);

            services.AddDbContext<AppDbContext>(o =>
                AppDbContext.Configure(o, config.Required("ConnectionStrings:Default"), config["Database:EntraTenantId"]));

            services.AddSingleton(new AIClient.AIClient(config).GetClient());
            services.AddSingleton(s => s.GetRequiredService<AzureOpenAIClient>().GetChatClient(options.ChatDeployment));
            services.AddSingleton(s => s.GetRequiredService<AzureOpenAIClient>().GetEmbeddingClient(options.EmbeddingDeployment));

            services.AddSingleton<EmbeddingService>();
            services.AddScoped<IngestionService>();
            services.AddScoped<RetrievalService>();
            services.AddScoped<IKnowledgeSearch>(sp => sp.GetRequiredService<RetrievalService>());
            services.AddSingleton(new Persona(
                config["Profile:Name"] ?? "Phuoc",
                Path.GetFullPath(config["Profile:PersonaPath"] ?? Path.Combine(Directory.GetCurrentDirectory(), "Persona.md"))));
            services.AddScoped<ChatService>();

            return services;
        }

        /// <summary>Folder holding the knowledge Markdown files (setting Rag:KnowledgePath, default ./Knowledge).</summary>
        public static string KnowledgeFolder(IConfiguration config) =>
            Path.GetFullPath(config["Rag:KnowledgePath"] ?? Path.Combine(Directory.GetCurrentDirectory(), "Knowledge"));
    }
}
