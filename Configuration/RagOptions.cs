namespace RAGMovieAppSK.Configuration;

/// <summary>
/// Strongly typed settings bound from the "Rag" section of appsettings.json.
/// Mirrors the constants that used to be hard-coded at the top of the console app's Main method.
/// </summary>
public class RagOptions
{
    public const string SectionName = "Rag";

    /// <summary>
    /// Which chat completion provider to use, matched case-insensitively against a registered
    /// IChatProviderConfigurator.ProviderName - "Ollama" or "Gemini" today. Embeddings and the Qdrant
    /// vector store always stay on Ollama regardless of this setting; only chat completion switches.
    /// To add another provider (OpenAI, Azure OpenAI, etc.), implement IChatProviderConfigurator in
    /// its own file under Services/ChatProviders and list it in Program.cs - nothing else changes.
    /// </summary>
    public string ChatProvider { get; set; } = "Ollama";

    public string OllamaEndpoint { get; set; } = "http://localhost:11434";
    public string QdrantEndpoint { get; set; } = "http://localhost:6334";

    /// <summary>Ollama chat model id. Only used when ChatProvider is "Ollama".</summary>
    public string ChatModelId { get; set; } = "qwen2.5:14b";

    public string EmbeddingModelId { get; set; } = "nomic-embed-text";
    public string CollectionName { get; set; } = "movies";
    public int TopK { get; set; } = 10;
    public int HttpTimeoutMinutes { get; set; } = 5;

    /// <summary>Settings for the Gemini chat provider. Only used when ChatProvider is "Gemini".</summary>
    public GeminiOptions Gemini { get; set; } = new();

    /// <summary>
    /// Whether to advertise the MoviePlugin's kernel functions (e.g. CompareMovies) to the chat model
    /// for auto-invocation. Only tool-calling-capable models support this. For Ollama, check the
    /// model's page on https://ollama.com/library for a "Tools" badge before turning this on (e.g.
    /// qwen2.5 has one, phi3.5/gemma2 don't - Ollama's connector throws
    /// OllamaSharp.Models.Exceptions.ModelDoesNotSupportToolsException otherwise). Gemini 2.5 Flash
    /// supports tool calling natively, so this can stay true when ChatProvider is "Gemini". When
    /// false, RAG answers still work normally - only the plugin's auto-invoked functions are skipped.
    /// </summary>
    public bool EnableFunctionCalling { get; set; } = true;

    /// <summary>
    /// Folder scanned for local files to fold into RAG answers alongside the Qdrant movie collection.
    /// If left blank, defaults to a "documents" folder next to the running app.
    /// </summary>
    public string DocumentsFolder { get; set; } = string.Empty;

    /// <summary>Separate Qdrant collection used for indexed file chunks, kept apart from "movies".</summary>
    public string DocumentsCollectionName { get; set; } = "documents";

    /// <summary>
    /// File extensions (with the dot) that get indexed. Everything else in the folder is ignored.
    /// .pdf and .docx are extracted with PdfPig / DocumentFormat.OpenXml respectively; note legacy
    /// binary .doc is not supported (it isn't an OOXML format) - convert those to .docx first.
    /// </summary>
    public string[] DocumentExtensions { get; set; } = [".txt", ".md", ".pdf", ".docx"];

    /// <summary>Max characters per chunk when splitting a file's text before embedding.</summary>
    public int DocumentChunkSize { get; set; } = 1000;

    /// <summary>Characters of overlap between consecutive chunks of the same file.</summary>
    public int DocumentChunkOverlap { get; set; } = 150;

    /// <summary>How many document chunks to retrieve per question.</summary>
    public int DocumentTopK { get; set; } = 5;

    /// <summary>
    /// Minimum seconds between folder re-scans. Unchanged files are always skipped (by content hash)
    /// regardless of this value; this just throttles how often the folder listing itself is refreshed.
    /// </summary>
    public int FileRescanIntervalSeconds { get; set; } = 30;
}
