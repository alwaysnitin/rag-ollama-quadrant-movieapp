# RAGMovieAppSK — REST API

The console REPL has been converted into an ASP.NET Core Web API. All pipeline logic (Ollama chat +
embeddings via Semantic Kernel, Qdrant vector search, movie seeding, function-calling plugin) is unchanged —
it now lives behind HTTP endpoints instead of a `Console.ReadLine()` loop.

## Run

```
dotnet run --project RAGMovieAppSK
```

Requires Ollama running locally with `qwen2.5:14b` and `nomic-embed-text` pulled, and Qdrant reachable at
`localhost:6334`. Endpoints, model ids, and timeouts are configurable in `appsettings.json` under `"Rag"`.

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

## Switching the chat model / tool calling

`Rag:ChatModelId` is just a config value, so swapping models (e.g. to a smaller/faster one) needs no code
changes. One thing to check when you do: `MoviePlugin.CompareMovies` is invoked automatically via
`FunctionChoiceBehavior.Auto()`, which requires a tool-calling-capable model. Not all Ollama models support
this - check the model's page on https://ollama.com/library for a "Tools" badge (`qwen2.5` has one;
`phi3.5`, `gemma2`, etc. don't). If the model doesn't support tools, Ollama's connector throws
`OllamaSharp.Models.Exceptions.ModelDoesNotSupportToolsException` the moment a request is sent.

Set `Rag:EnableFunctionCalling` to `false` for models without tool support - RAG answers are unaffected,
since the Qdrant/document context is injected directly into the prompt rather than fetched via a function
call; only the plugin's auto-invoked functions (side-by-side movie comparisons) stop firing. Flip it back to
`true` when you're on a tool-calling model again.

## Notes

- Chat history is in-memory (`ConcurrentDictionary`), so it resets on restart and won't work across multiple
  instances/replicas as-is — swap in a distributed cache (Redis, etc.) if you scale out.
- The Qdrant collection is seeded once at startup if it doesn't already exist, same check the console app did.
- Ollama/Qdrant SDK types here are still marked experimental (`SKEXPxxxx`); warnings are suppressed project-wide
  in the `.csproj` rather than per-method, since a top-level `Program.cs` has no method to attribute.
