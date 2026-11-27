using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Phuoc_AI.Core;
using Phuoc_AI.Core.Chat;
using Phuoc_AI.Core.Configuration;
using Phuoc_AI.Core.Evals;
using Phuoc_AI.Core.Rag;
using Phuoc_AI.Web;

// Usage:
//   dotnet run                       web UI at http://localhost:5080 (chat + ingestion)
//   dotnet run -- chat [--debug]     chat in the console (--debug shows retrieved sections)
//   dotnet run -- ingest [folder]    load Markdown files (default: ./Knowledge) into the database
//   dotnet run -- eval [--no-judge] [--only id1,id2]   score the bot against Evals/cases.json
//   dotnet run -- eval --retrieval [--only ...]        compare search modes on retrieval only (fast, no answers)
//   dotnet run -- search "query" [--mode vector|keyword|hybrid]   show how every chunk ranks for a query

var config = AppConfig.Load();
var command = args.FirstOrDefault()?.ToLowerInvariant();

if (command is "ingest" or "chat" or "eval" or "search")
{
    var services = new ServiceCollection().AddPhuocAi(config);
#pragma warning disable ASP0000 // Console commands use their own container; the web host is never built in this branch.
    using var serviceProvider = services.BuildServiceProvider();
#pragma warning restore ASP0000
    using var scope = serviceProvider.CreateScope();

    if (command == "ingest")
        await RunIngestAsync(scope.ServiceProvider, args.Length > 1 ? Path.GetFullPath(args[1]) : ServiceRegistration.KnowledgeFolder(config));
    else if (command == "search")
        await RunSearchAsync(scope.ServiceProvider.GetRequiredService<RetrievalService>(), args.Skip(1).ToArray());
    else if (command == "eval")
        Environment.ExitCode = await RunEvalAsync(scope.ServiceProvider, args, ServiceRegistration.KnowledgeFolder(config));
    else
        await RunConsoleChatAsync(scope.ServiceProvider.GetRequiredService<ChatService>(), args.Contains("--debug", StringComparer.OrdinalIgnoreCase));
    return;
}

await RunWebAsync();

async Task RunWebAsync()
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Configuration.AddConfiguration(config);
    builder.Services.AddPhuocAi(config);
    builder.Services.AddProblemDetails();

    // Local only: the UI has no sign-in, so it must not be reachable from the network.
    var url = config["Web:Url"] ?? "http://localhost:5080";
    builder.WebHost.UseUrls(url);

    var app = builder.Build();

    // Turn unexpected errors into a short JSON message the page can show.
    app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
    {
        var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(new { title = "Something went wrong", detail = error?.Message });
    }));

    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapPhuocAiApi(ServiceRegistration.KnowledgeFolder(config));

    Console.WriteLine($"Phuoc-AI UI: open {url} (Ctrl+C to stop)");
    await app.RunAsync();
}

static async Task RunIngestAsync(IServiceProvider sp, string folder)
{
    Console.WriteLine($"Ingesting {folder}");
    var result = await sp.GetRequiredService<IngestionService>().IngestAsync(folder);
    foreach (var f in result.Files)
        Console.WriteLine($"  {f.Source}: {f.Sections} chunk(s), {f.ToEmbed} embedded");
    Console.WriteLine($"Ingest done: {result.Added} added, {result.Unchanged} unchanged, {result.Removed} removed.");
}

static async Task RunSearchAsync(RetrievalService retrieval, string[] args)
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var modeIndex = Array.FindIndex(args, a => a.Equals("--mode", StringComparison.OrdinalIgnoreCase));
    var mode = modeIndex >= 0 && modeIndex + 1 < args.Length ? Enum.Parse<SearchMode>(args[modeIndex + 1], ignoreCase: true) : SearchMode.Hybrid;
    var query = string.Join(' ', args.Where((_, i) => modeIndex < 0 || (i != modeIndex && i != modeIndex + 1)));

    var results = await retrieval.RankAsync(query, mode);
    Console.WriteLine($"{mode} search: {query}\n");
    Console.WriteLine($"{"#",3}  {"dist",5}  {"bm25",5}  chunk");
    for (var i = 0; i < Math.Min(results.Count, 15); i++)
        Console.WriteLine($"{i + 1,3}  {results[i].Distance,5:0.000}  {results[i].KeywordScore,5:0.00}  {results[i].Source}#{results[i].Content.Split('\n')[0]}");
}

static async Task<int> RunEvalAsync(IServiceProvider sp, string[] args, string knowledgeFolder)
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;

    var casesPath = Path.Combine(Directory.GetCurrentDirectory(), "Evals", "cases.json");
    var cases = EvalRunner.LoadCases(casesPath);

    var onlyIndex = Array.FindIndex(args, a => a.Equals("--only", StringComparison.OrdinalIgnoreCase));
    if (onlyIndex >= 0 && onlyIndex + 1 < args.Length)
    {
        var ids = args[onlyIndex + 1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        cases = cases.Where(c => ids.Contains(c.Id)).ToList();
    }

    if (args.Contains("--retrieval", StringComparer.OrdinalIgnoreCase))
    {
        var retrievalEval = new RetrievalEval(sp.GetRequiredService<ChatService>(), sp.GetRequiredService<RetrievalService>(), sp.GetRequiredService<RagOptions>().TopK);
        return await retrievalEval.RunAsync(cases);
    }

    var useJudge = !args.Contains("--no-judge", StringComparer.OrdinalIgnoreCase);
    var notes = EvalRunner.LoadReferenceNotes(knowledgeFolder);
    var runner = new EvalRunner(sp.GetRequiredService<ChatService>(), sp.GetRequiredService<OpenAI.Chat.ChatClient>(), notes);

    static string Mark(bool? pass) => pass switch { true => "ok  ", false => "FAIL", null => " -  " };

    Console.WriteLine($"Running {cases.Count} case(s){(useJudge ? " with LLM judge" : " (no judge)")}\n");
    Console.WriteLine($"{"",-6} {"case",-22} {"retr",-5} {"keyw",-5} {"judge",-5} {"time",6}");

    var results = await runner.RunAsync(cases, useJudge, r =>
    {
        Console.ForegroundColor = r.Passed ? ConsoleColor.Green : ConsoleColor.Red;
        Console.Write(r.Passed ? "PASS  " : "FAIL  ");
        Console.ResetColor();
        Console.WriteLine($"{r.Id,-22} {Mark(r.RetrievalPass),-5} {Mark(r.KeywordPass),-5} {Mark(r.JudgePass),-5} {r.LatencyMs / 1000.0,5:0.0}s");
    });

    foreach (var r in results.Where(r => !r.Passed))
    {
        Console.WriteLine($"\n--- {r.Id}: {r.Question}");
        if (r.Error is not null) { Console.WriteLine($"  error:     {r.Error}"); continue; }
        Console.WriteLine($"  search:    {r.SearchQuery}");
        Console.WriteLine($"  answer:    {r.Answer.ReplaceLineEndings(" ")}");
        if (r.MissingSources.Count > 0) Console.WriteLine($"  not found: {string.Join(", ", r.MissingSources)}");
        if (r.MissingKeywords.Count > 0) Console.WriteLine($"  missing:   {string.Join(", ", r.MissingKeywords)}");
        if (r.JudgePass == false) Console.WriteLine($"  judge:     {r.JudgeReason}");
        if (r.RetrievalPass == false) Console.WriteLine($"  retrieved: {string.Join(" | ", r.Retrieved)}");
    }

    var summary = System.Text.Json.JsonSerializer.Serialize(EvalRunner.Summarize(results), new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    Console.WriteLine($"\nSummary {summary}");
    Console.WriteLine($"Saved: {EvalRunner.SaveResults(results, Path.Combine(Directory.GetCurrentDirectory(), "Evals", "results"))}");

    return results.All(r => r.Passed) ? 0 : 1;
}

static async Task RunConsoleChatAsync(ChatService chat, bool debug)
{
    var history = new List<ChatTurn>();
    Console.WriteLine("You're chatting with Phuoc (AI version). Type 'exit' to quit.");

    while (true)
    {
        Console.Write("User: ");
        var userPrompt = Console.ReadLine();

        if (userPrompt is null) break; // end of input
        userPrompt = userPrompt.Trim();
        if (userPrompt.Length == 0) continue;
        if (userPrompt is "exit" or "quit") break;

        try
        {
            var answer = await chat.AskAsync(userPrompt, history);

            if (debug)
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine($"[debug] search: {answer.SearchQuery}");
                Console.WriteLine($"[debug] tokens: rewrite {answer.RewriteUsage}, answer {answer.AnswerUsage}");
                if (answer.Sources.Count == 0) Console.WriteLine("[debug] no chunks under the distance cutoff");
                foreach (var s in answer.Sources)
                    Console.WriteLine($"[debug] {s.Distance:0.000}  {s.Source}  {s.Content.Split('\n')[0]}");
                Console.ResetColor();
            }

            Console.WriteLine($"Phuoc: {answer.Answer}");
            history.Add(new ChatTurn("user", userPrompt));
            history.Add(new ChatTurn("assistant", answer.Answer));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Phuoc: Sorry, something went wrong ({ex.Message}).");
        }
    }
}
