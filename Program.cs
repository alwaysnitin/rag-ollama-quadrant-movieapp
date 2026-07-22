using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Plugins.Core;
using Qdrant.Client;
using RAGMovieAppSK;
using RAGMovieAppSK.Configuration;
using RAGMovieAppSK.Models;
using RAGMovieAppSK.Services;
using RAGMovieAppSK.Services.ChatProviders;

var builder = WebApplication.CreateBuilder(args);

// Secrets (currently just Rag:Gemini:ApiKey) live in appsettings.Secrets.json, which is gitignored -
// see appsettings.Secrets.example.json for the expected shape. Loaded after the default sources
// (appsettings.json, appsettings.{Environment}.json, env vars, command line) so it overrides just the
// secret values without duplicating the rest of the Rag section. Note this also means it wins over
// environment variables locally - fine for a dev-only file, but don't ship this file to a real
// deployment; use real env vars or a secret manager there instead.
builder.Configuration.AddJsonFile("appsettings.Secrets.json", optional: true, reloadOnChange: true);

var ragOptions = builder.Configuration.GetSection(RagOptions.SectionName).Get<RagOptions>() ?? new RagOptions();
builder.Services.AddSingleton(ragOptions);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

// ---- Semantic Kernel + Qdrant wiring ----
var kernelBuilder = Kernel.CreateBuilder();

// Chat completion provider is chosen via Rag:ChatProvider ("Ollama" or "Gemini" today). Add a new
// IChatProviderConfigurator implementation under Services/ChatProviders and list it here to support
// another provider later - nothing else in the app needs to change.
var chatProviders = new List<IChatProviderConfigurator>
{
    new OllamaChatProvider(),
    new GeminiChatProvider()
};

var chatProvider = chatProviders.FirstOrDefault(p => string.Equals(p.ProviderName, ragOptions.ChatProvider, StringComparison.OrdinalIgnoreCase))
    ?? throw new InvalidOperationException(
        $"Unknown Rag:ChatProvider '{ragOptions.ChatProvider}'. Known providers: {string.Join(", ", chatProviders.Select(p => p.ProviderName))}.");

chatProvider.Configure(kernelBuilder, ragOptions);

// Embeddings and the Qdrant vector store always stay on Ollama, regardless of chat provider.
var ollamaEmbeddingHttpClient = new HttpClient
{
    BaseAddress = new Uri(ragOptions.OllamaEndpoint),
    Timeout = TimeSpan.FromMinutes(ragOptions.HttpTimeoutMinutes)
};

kernelBuilder.Services.AddOllamaEmbeddingGenerator(
    modelId: ragOptions.EmbeddingModelId,
    httpClient: ollamaEmbeddingHttpClient
);

kernelBuilder.AddQdrantVectorStore();

kernelBuilder.Plugins.AddFromType<MoviePlugin>();
// TimePlugin/MathPlugin give the model real current-date and arithmetic results via tool calls,
// instead of it guessing "today" or doing math itself. Only actually invoked when
// Rag:EnableFunctionCalling is true and the chat model supports tool calling (see RagChatService).
kernelBuilder.Plugins.AddFromType<TimePlugin>();
kernelBuilder.Services.AddSingleton<MovieApiService>();
kernelBuilder.Services.AddSingleton(_ => new QdrantClient(new Uri(ragOptions.QdrantEndpoint)));

var kernel = kernelBuilder.Build();

// Expose the pieces the RAG service needs as ASP.NET Core DI singletons.
builder.Services.AddSingleton(kernel);
builder.Services.AddSingleton(kernel.Services.GetRequiredService<IVectorStore>());
builder.Services.AddSingleton(kernel.Services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>());
builder.Services.AddSingleton(kernel.GetRequiredService<IChatCompletionService>());
builder.Services.AddSingleton<FileIndexService>();
builder.Services.AddSingleton<RagChatService>();

var app = builder.Build();

app.UseCors();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Seed the Qdrant "movies" collection and index the documents folder once at startup (mirrors the
// original console app's check-then-seed logic; the file index additionally skips unchanged files).
using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<RagChatService>().EnsureSeededAsync();
    await scope.ServiceProvider.GetRequiredService<FileIndexService>().EnsureIndexedAsync(force: true);
}

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }))
   .WithName("Health");

app.MapGet("/api/movies", () =>
{
    var movies = MovieDatabase.GetMovies()
        .Select(m => new MovieSummaryDto(m.Title, m.PublishDate, m.Description, m.Reference))
        .ToList();
    return Results.Ok(movies);
})
   .WithName("ListMovies");

app.MapPost("/api/movies/search", async (MovieSearchRequest request, RagChatService rag, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Query))
        return Results.BadRequest("Query is required.");

    var top = request.Top <= 0 ? 5 : request.Top;
    var matches = await rag.SearchMoviesAsync(request.Query, top, ct);
    return Results.Ok(matches);
})
   .WithName("SearchMovies");

app.MapPost("/api/documents/search", async (DocumentSearchRequest request, FileIndexService fileIndex, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Query))
        return Results.BadRequest("Query is required.");

    var top = request.Top <= 0 ? 5 : request.Top;
    var matches = await fileIndex.SearchDocumentsAsync(request.Query, top, ct);
    return Results.Ok(matches);
})
   .WithName("SearchDocuments");

app.MapPost("/api/documents/reindex", async (FileIndexService fileIndex, CancellationToken ct) =>
{
    await fileIndex.EnsureIndexedAsync(force: true, ct: ct);
    return Results.Ok(new { status = "reindexed" });
})
   .WithName("ReindexDocuments");

app.MapPost("/api/chat", async (ChatRequestDto request, RagChatService rag, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Question))
        return Results.BadRequest("Question is required.");

    var sessionId = string.IsNullOrWhiteSpace(request.SessionId) ? Guid.NewGuid().ToString("N") : request.SessionId!;
    var response = await rag.AskAsync(sessionId, request.Question, ct);
    return Results.Ok(response);
})
   .WithName("Chat");

app.MapPost("/api/chat/stream", async (ChatRequestDto request, RagChatService rag, HttpContext http, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Question))
    {
        http.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    var sessionId = string.IsNullOrWhiteSpace(request.SessionId) ? Guid.NewGuid().ToString("N") : request.SessionId!;
    var stream = await rag.StartStreamAsync(sessionId, request.Question, ct);

    http.Response.ContentType = "text/event-stream";
    http.Response.Headers["Cache-Control"] = "no-cache";

    await WriteSseAsync(http, "session", JsonSerializer.Serialize(new { sessionId }), ct);
    await WriteSseAsync(http, "references", JsonSerializer.Serialize(stream.References), ct);

    await foreach (var token in stream.Tokens.WithCancellation(ct))
    {
        await WriteSseAsync(http, "token", JsonSerializer.Serialize(token), ct);
    }

    await WriteSseAsync(http, "done", "{}", ct);
})
   .WithName("ChatStream");

app.MapDelete("/api/chat/{sessionId}", (string sessionId, RagChatService rag) =>
{
    return rag.ClearSession(sessionId) ? Results.NoContent() : Results.NotFound();
})
   .WithName("ClearChatSession");

app.Run();

static async Task WriteSseAsync(HttpContext http, string eventName, string data, CancellationToken ct)
{
    await http.Response.WriteAsync($"event: {eventName}\ndata: {data}\n\n", ct);
    await http.Response.Body.FlushAsync(ct);
}
