using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Phuoc_AI.Core;
using Phuoc_AI.Core.Chat;
using Phuoc_AI.Core.Rag;

namespace Phuoc_AI.Web
{
    public record ChatRequest(string? Message, List<ChatTurn>? History);

    public record SourceDto(string File, string Section, string Content, double Distance);

    public record ChatResponse(string Answer, string SearchQuery, List<SourceDto> Sources);

    public static class WebApi
    {
        private const int MaxMessageLength = 2000;
        private const int MaxHistoryMessages = 40;

        public static void MapPhuocAiApi(this IEndpointRouteBuilder app, string knowledgeFolder)
        {
            var api = app.MapGroup("/api");

            api.MapPost("/chat", async (ChatRequest request, ChatService chat) =>
            {
                var message = request.Message?.Trim() ?? "";
                if (message.Length == 0)
                    return Results.Problem("Message is empty.", statusCode: StatusCodes.Status400BadRequest);
                if (message.Length > MaxMessageLength)
                    return Results.Problem($"Message is longer than {MaxMessageLength} characters.", statusCode: StatusCodes.Status400BadRequest);

                var history = (request.History ?? [])
                    .Where(t => t is { Content.Length: > 0 } && (t.Role is "user" or "assistant"))
                    .TakeLast(MaxHistoryMessages)
                    .ToList();

                var answer = await chat.AskAsync(message, history);

                return Results.Ok(new ChatResponse(
                    answer.Answer,
                    answer.SearchQuery,
                    answer.Sources.Select(ToSourceDto).ToList()));
            });

            api.MapGet("/knowledge", async (IngestionService ingestion) =>
            {
                var plan = await ingestion.PlanAsync(knowledgeFolder);
                return Results.Ok(new
                {
                    plan.Folder,
                    plan.Files,
                    plan.OrphanRows,
                    plan.RowsInDatabase,
                    plan.ToEmbed,
                    plan.ToRemove,
                    plan.UpToDate,
                    IsRunning = IngestionService.IsRunning,
                });
            });

            api.MapPost("/ingest", async (IngestionService ingestion) =>
            {
                try
                {
                    return Results.Ok(await ingestion.IngestAsync(knowledgeFolder));
                }
                catch (IngestionAlreadyRunningException ex)
                {
                    return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
                }
            });
        }

        // A chunk is "Heading > Path\nbody"; split the path off so the UI can show it as a label.
        private static SourceDto ToSourceDto(RetrievedChunk chunk)
        {
            var newline = chunk.Content.IndexOf('\n');
            var section = newline > 0 ? chunk.Content[..newline] : "";
            var body = newline > 0 ? chunk.Content[(newline + 1)..] : chunk.Content;
            return new SourceDto(chunk.Source, section, body.Trim(), Math.Round(chunk.Distance, 3));
        }
    }
}
