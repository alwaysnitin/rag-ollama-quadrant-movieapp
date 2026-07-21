namespace RAGMovieAppSK.Models;

/// <summary>Incoming chat request. SessionId is optional; a new one is minted if omitted.</summary>
public record ChatRequestDto(string? SessionId, string Question);

/// <summary>Full (non-streaming) chat response.</summary>
public record ChatResponseDto(string SessionId, string Answer, IReadOnlyList<ReferenceDto> References);

/// <summary>
/// A source the answer was grounded on, with the vector-search match score. Source is "movie" for
/// Qdrant movie hits or "document" for hits from the indexed documents folder.
/// </summary>
public record ReferenceDto(string Title, string Reference, double MatchPercent, string Source = "movie");

/// <summary>Plain movie listing, no embeddings.</summary>
public record MovieSummaryDto(string Title, int PublishDate, string Description, string Reference);

/// <summary>Vector-search request against the movie collection (no LLM call).</summary>
public record MovieSearchRequest(string Query, int Top = 5);

/// <summary>A single vector-search hit, with its similarity score.</summary>
public record MovieMatchDto(string Title, string Description, int PublishDate, string Reference, double MatchPercent);

/// <summary>Vector-search request against the indexed documents folder (no LLM call).</summary>
public record DocumentSearchRequest(string Query, int Top = 5);

/// <summary>A single document-chunk vector-search hit, with its similarity score.</summary>
public record DocumentMatchDto(string FileName, string FilePath, int ChunkIndex, string Snippet, double MatchPercent);
