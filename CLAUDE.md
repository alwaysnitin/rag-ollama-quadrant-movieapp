# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

```bash
# Run the app (dev mode, Swagger UI at /swagger)
dotnet run --project RAGMovieAppSK

# Build
dotnet build

# Publish
dotnet publish -c Release
```

There are no automated tests in this project.

## Prerequisites

- **Ollama** running at `http://localhost:11434` with `nomic-embed-text` pulled — embeddings always use it regardless of the chat provider.
- **Qdrant** reachable at `http://localhost:6334` (gRPC port).
- For Gemini chat: a Gemini API key in `appsettings.Secrets.json` (gitignored, copy from `appsettings.Secrets.example.json`).

## Architecture

This is an ASP.NET Core Minimal API (net9.0) that wraps a RAG pipeline over two data sources: a seeded Qdrant movie collection and a locally indexed documents folder. All endpoints are registered directly in `Program.cs` — there are no controllers.

### Core pipeline (`Services/RagChatService.cs`)

Every chat turn (`BuildTurnAsync`) does:
1. Embeds the question via Ollama `nomic-embed-text`
2. Vector-searches the Qdrant "movies" collection
3. Calls `FileIndexService.SearchDocumentsAsync` to search the indexed documents folder
4. Builds a grounded prompt that includes both result sets plus the real current date/time
5. Streams the answer through Semantic Kernel's `IChatCompletionService`, with optional `FunctionChoiceBehavior.Auto()` for tool calling

Per-session `ChatHistory` is held in a `ConcurrentDictionary<string, ChatHistory>` — in-memory only, resets on restart.

### Document indexing (`Services/FileIndexService.cs`)

Scans `Rag:DocumentsFolder` for `.txt`, `.md`, `.pdf`, `.docx` files, chunks them (by `Rag:DocumentChunkSize`/`Rag:DocumentChunkOverlap` in characters), embeds each chunk, and upserts into a separate Qdrant collection (`Rag:DocumentsCollectionName`, default `"documents"`). A `.rag-file-index.json` manifest (stored in the documents folder itself) tracks SHA-256 content hashes and Qdrant chunk IDs so unchanged files are never re-extracted or re-embedded. Called at startup with `force: true`, then throttled by `Rag:FileRescanIntervalSeconds` on each chat turn. `POST /api/documents/reindex` bypasses the throttle.

### Chat provider pattern (`Services/ChatProviders/`)

`IChatProviderConfigurator` is the extension point for swapping chat backends. `Program.cs` builds a list of configurators and picks one by matching `Rag:ChatProvider` against `ProviderName`. Only `IChatCompletionService` switches; `IEmbeddingGenerator` always stays on Ollama.

**To add a new provider** (OpenAI, Azure OpenAI, Anthropic, etc.): create a new file under `Services/ChatProviders/` implementing `IChatProviderConfigurator`, add its NuGet connector, extend `RagOptions` with its settings if needed, and add one entry to the `chatProviders` list in `Program.cs`. Nothing else changes.

### Kernel plugins

Two plugins are registered: `MoviePlugin` (CompareMovies) and `TimePlugin` (real current date/time lookups). They only fire when `Rag:EnableFunctionCalling` is `true` and the chat model supports tool calling. Set `EnableFunctionCalling: false` for Ollama models without a "Tools" badge (e.g. phi3.5, gemma2) — RAG still works, only plugin auto-invocation is disabled. Note: `MathPlugin` was removed from `Microsoft.SemanticKernel.Plugins.Core` in 1.51.0-preview; the package now ships only `TimePlugin`, `TextPlugin`, `HttpPlugin`, `FileIOPlugin`, and `ConversationSummaryPlugin`.

### Configuration (`Configuration/RagOptions.cs`)

All settings live under the `"Rag"` JSON section. Key fields:

| Field | Default | Notes |
|---|---|---|
| `ChatProvider` | `"Ollama"` | `"Ollama"` or `"Gemini"` |
| `ChatModelId` | `"qwen2.5:14b"` | Ollama only |
| `EmbeddingModelId` | `"nomic-embed-text"` | Always Ollama |
| `QdrantEndpoint` | `"http://localhost:6334"` | gRPC |
| `EnableFunctionCalling` | `true` | Must be false for non-tool-capable Ollama models |
| `DocumentsFolder` | `""` (→ `./documents`) | Folder scanned for local RAG files |
| `Gemini:ApiKey` | — | Put in `appsettings.Secrets.json`, never `appsettings.json` |

### NuGet version pinning

All `Microsoft.SemanticKernel.Connectors.*` packages **must stay on the same version**. The `Microsoft.Extensions.VectorData` package had breaking renames in its May 2025 release (`VectorStoreRecordVectorAttribute` → `VectorStoreVectorAttribute`, `IVectorStore` API changes, etc.). Pulling one connector ahead of the others pulls in the post-rename package via NuGet resolution and breaks compilation. Experimental SK warnings are suppressed project-wide via `<NoWarn>` in the `.csproj`.

### Secrets

`Rag:Gemini:ApiKey` (and future API keys) go in `appsettings.Secrets.json` (gitignored). Copy `appsettings.Secrets.example.json` and fill it in. This file is loaded last in `Program.cs` so it overrides other sources. Do not commit it; use real env vars or a secret manager in production.
