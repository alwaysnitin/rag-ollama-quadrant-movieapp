# RAGMovieAppSK — REST API

The console REPL has been converted into an ASP.NET Core Web API. All pipeline logic (Ollama chat +
embeddings via Semantic Kernel, Qdrant vector search, movie seeding, function-calling plugin) is unchanged —
it now lives behind HTTP endpoints instead of a `Console.ReadLine()` loop.

## Run

```
dotnet run --project RAGMovieAppSK
```

Requires Ollama running locally with `nomic-embed-text` pulled (embeddings always use it) and Qdrant reachable
at `localhost:6334`. For chat completion, either pull an Ollama chat model too (default `qwen2.5:14b`) or set
`Rag:ChatProvider` to `"Gemini"` with an API key - see "Chat provider" below. Endpoints, model ids, and
timeouts are configurable in `appsettings.json` under `"Rag"`.

Swagger UI opens automatically in Development at `/swagger`.

## Endpoints

- `GET /api/health` — liveness check.
- `GET /api/movies` — plain listing of the seed movie data (no embeddings/vector search).
- `POST /api/movies/search` — `{ "query": "...", "top": 5 }` → pure Qdrant vector search, no LLM call. Useful
  for testing retrieval quality in isolation.
- `POST /api/documents/search` — `{ "query": "...", "top": 5 }` → pure vector search over the indexed
  documents folder, no LLM call.
- `POST /api/documents/reindex` — forces an immediate rescan of the documents folder, bypassing the normal
  throttle. Unchanged files are still skipped (by content hash).
- `POST /api/chat` — `{ "sessionId": "optional", "question": "..." }` → `{ sessionId, answer, references }`.
  Omit `sessionId` to start a new conversation; reuse the returned one for follow-up turns (chat history is
  kept server-side, in memory, per session). `references` now includes a `"source"` field: `"movie"` for
  Qdrant movie hits, `"document"` for hits from the documents folder.
- `POST /api/chat/stream` — same request body, but responds with Server-Sent Events (`text/event-stream`):
  a `session` event, a `references` event, one `token` event per streamed chunk, then `done`.
- `DELETE /api/chat/{sessionId}` — drops that session's chat history.

## Documents folder (RAG over local files)

Set `Rag:DocumentsFolder` in `appsettings.json` to a folder path. Every chat turn now searches that folder's
indexed content in addition to the Qdrant "movies" collection, and folds matching excerpts into the same
context sent to the model. If left blank, it defaults to a `documents` folder next to the built app.

- Only files with an extension listed in `Rag:DocumentExtensions` are indexed (default: `.txt`, `.md`, `.pdf`,
  `.docx`). PDFs are parsed with `UglyToad.PdfPig` and Word files with Microsoft's `DocumentFormat.OpenXml` —
  both pure .NET libraries, no external processes or Python involved. Legacy binary `.doc` (pre-2007, not
  OOXML) isn't supported; convert those to `.docx` first. A file that fails to parse (corrupt/encrypted PDF,
  malformed docx) is logged via `ILogger<FileIndexService>` and skipped, so it can't fail the whole scan or
  the chat request that triggered it.
- Files are chunked (`Rag:DocumentChunkSize` / `Rag:DocumentChunkOverlap`, in characters) and each chunk is
  embedded and upserted into its own Qdrant collection (`Rag:DocumentsCollectionName`, default `"documents"`),
  kept separate from the movie collection.
- **Not re-extracted every time:** a JSON manifest (`.rag-file-index.json`, written inside the documents
  folder) tracks each file's path, a SHA-256 hash of its contents, and the Qdrant chunk ids it produced. On
  each scan, a file is only re-read/re-chunked/re-embedded if its hash has changed since the last scan;
  unchanged files are skipped entirely. Files deleted from the folder have their previously-indexed chunks
  removed from Qdrant too.
- Scans are also throttled by `Rag:FileRescanIntervalSeconds` (default 30s) so a busy chat endpoint isn't
  hitting the filesystem on every request — call `POST /api/documents/reindex` to force an immediate rescan
  (e.g. right after dropping a new file in).

## Chat provider: Ollama or Gemini

`Rag:ChatProvider` picks which LLM answers chat requests - `"Ollama"` (default) or `"Gemini"`. Embeddings and
the Qdrant vector store (movies + documents folder) always stay on Ollama's `nomic-embed-text` regardless of
this setting; only chat completion switches. This works because `RagChatService`/`FileIndexService` only
depend on Semantic Kernel's `IChatCompletionService`/`IEmbeddingGenerator` abstractions, never a concrete
provider - see `Services/ChatProviders/`:

- `IChatProviderConfigurator` - the interface each provider implements.
- `OllamaChatProvider.cs` - wires `Rag:ChatModelId` against `Rag:OllamaEndpoint` (unchanged behavior).
- `GeminiChatProvider.cs` - wires Google's Gemini API using `Rag:Gemini:ApiKey` and `Rag:Gemini:ModelId`
  (default `gemini-2.5-flash`). Get a free key from https://aistudio.google.com/apikey. Throws a clear
  `InvalidOperationException` at startup if `Rag:ChatProvider` is `"Gemini"` and no API key is set.

To use Gemini: set `"ChatProvider": "Gemini"` in `appsettings.json`, then put your API key in
`appsettings.Secrets.json` (see "Secrets" below) instead of `appsettings.json`, then restart.

**Adding another provider later** (OpenAI, Azure OpenAI, Anthropic, etc.): add its NuGet connector, create one
new file under `Services/ChatProviders/` implementing `IChatProviderConfigurator`, add its options to
`RagOptions` if it needs any, and add one line to the `chatProviders` list in `Program.cs`. Nothing else in
the app changes.

## Tool calling (function calling)

`MoviePlugin.CompareMovies` is invoked automatically via `FunctionChoiceBehavior.Auto()`, which requires a
tool-calling-capable model:

- **Ollama**: not all models support this - check the model's page on https://ollama.com/library for a
  "Tools" badge (`qwen2.5` has one; `phi3.5`, `gemma2`, etc. don't). Without it, Ollama's connector throws
  `OllamaSharp.Models.Exceptions.ModelDoesNotSupportToolsException` the moment a request is sent.
- **Gemini**: `gemini-2.5-flash` supports tool calling natively, so `Rag:EnableFunctionCalling` can stay
  `true` there.

Set `Rag:EnableFunctionCalling` to `false` for models without tool support - RAG answers are unaffected,
since the Qdrant/document context is injected directly into the prompt rather than fetched via a function
call; only the plugin's auto-invoked functions (side-by-side movie comparisons, date/math below) stop firing.

## Date and math accuracy

LLMs are unreliable at "what's today's date" and multi-step arithmetic on their own, so this is handled two ways:

- **Always on, any model**: every chat turn now injects the real current date/time (`DateTime.Now`, server
  clock) directly into the prompt as ground truth (`BuildTurnAsync` in `RagChatService.cs`), and the system
  message tells the model to trust it over its own sense of "today". Works even without tool calling, but the
  model still has to reason/calculate over it itself.
- **Precise, tool-calling models only**: `Microsoft.SemanticKernel.Plugins.Core`'s built-in `TimePlugin` and
  `MathPlugin` are registered alongside `MoviePlugin` in `Program.cs`, exposing real date/time lookups and
  arithmetic (add, subtract, etc.) as kernel functions. With `Rag:EnableFunctionCalling: true` and a
  tool-calling model (Gemini, or an Ollama model with a "Tools" badge), the model calls these instead of
  computing dates/sums itself - much more reliable for anything date- or math-heavy.

This covers generic "what's today" / arithmetic questions well. It does **not** by itself fix retrieval for
something like "which invoices are due in the future": that also needs the due dates to be searchable/
filterable in the first place, which vector similarity search alone doesn't guarantee (a chunk containing
`Due Date: 2026-09-01` won't necessarily rank high for a query like "invoices due soon" just because the date
is in the future). If that's the goal, the next step would be extracting due dates/amounts as structured,
filterable fields at indexing time and querying them directly in C# rather than relying on the LLM to filter
retrieved text - ask if you want that built out.

## Secrets

`Rag:Gemini:ApiKey` (and any future API keys) lives in **`appsettings.Secrets.json`**, not `appsettings.json`.
That file is listed in `.gitignore` and never gets committed. `appsettings.Secrets.example.json` *is*
committed and shows the expected shape with a placeholder value - copy it to `appsettings.Secrets.json` and
fill in the real key:

```
cp appsettings.Secrets.example.json appsettings.Secrets.json
```

`Program.cs` loads it via `builder.Configuration.AddJsonFile("appsettings.Secrets.json", optional: true, ...)`
right after the default config sources, so it only needs to contain the keys you're overriding - it's merged
with `appsettings.json`, not a full replacement. Note it's added last, so locally it takes precedence even
over environment variables; that's fine for a dev-only file, but don't deploy this file anywhere - use real
environment variables or a secret manager (Azure Key Vault, etc.) in production instead.

(`appsettings.json` and `appsettings.Development.json` are also gitignored in this repo already, so nothing
currently forces the split above - but keeping only the secret in its own file means you can safely start
tracking `appsettings.json` again later without an API key riding along.)

## Notes

- Chat history is in-memory (`ConcurrentDictionary`), so it resets on restart and won't work across multiple
  instances/replicas as-is — swap in a distributed cache (Redis, etc.) if you scale out.
- The Qdrant collection is seeded once at startup if it doesn't already exist, same check the console app did.
- Ollama/Qdrant SDK types here are still marked experimental (`SKEXPxxxx`); warnings are suppressed project-wide
  in the `.csproj` rather than per-method, since a top-level `Program.cs` has no method to attribute.
