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
- `POST /api/chat` — `{ "sessionId": "optional", "question": "..." }` → `{ sessionId, answer, references }`.
  Omit `sessionId` to start a new conversation; reuse the returned one for follow-up turns (chat history is
  kept server-side, in memory, per session).
- `POST /api/chat/stream` — same request body, but responds with Server-Sent Events (`text/event-stream`):
  a `session` event, a `references` event, one `token` event per streamed chunk, then `done`.
- `DELETE /api/chat/{sessionId}` — drops that session's chat history.

## Notes

- Chat history is in-memory (`ConcurrentDictionary`), so it resets on restart and won't work across multiple
  instances/replicas as-is — swap in a distributed cache (Redis, etc.) if you scale out.
- The Qdrant collection is seeded once at startup if it doesn't already exist, same check the console app did.
- Ollama/Qdrant SDK types here are still marked experimental (`SKEXPxxxx`); warnings are suppressed project-wide
  in the `.csproj` rather than per-method, since a top-level `Program.cs` has no method to attribute.
