using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.VectorData;
using RAGMovieAppSK.Configuration;
using RAGMovieAppSK.Models;
using UglyToad.PdfPig;

namespace RAGMovieAppSK.Services;

/// <summary>
/// Indexes files from <see cref="RagOptions.DocumentsFolder"/> into their own Qdrant collection, and
/// searches that collection. Supports plain text (.txt/.md), PDF (via PdfPig), and Word .docx (via
/// DocumentFormat.OpenXml) - both parsers are pure .NET, no external processes involved.
///
/// A small JSON manifest (file path -> content hash + the chunk ids that came from it) is kept
/// next to the documents so unchanged files are never re-read or re-embedded: a rescan hashes each
/// file and only extracts/chunks/embeds it again if the hash changed since last time. Files removed
/// from the folder have their previously-indexed chunks deleted too. A file that fails to parse
/// (corrupt/encrypted PDF, malformed docx, etc.) is logged and skipped rather than failing the whole scan.
/// </summary>
public class FileIndexService
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly IVectorStore _vectorStore;
    private readonly RagOptions _options;
    private readonly ILogger<FileIndexService> _logger;

    private readonly SemaphoreSlim _indexLock = new(1, 1);
    private Dictionary<string, IndexedFileEntry> _manifest = new();
    private bool _manifestLoaded;
    private DateTime _lastScanUtc = DateTime.MinValue;

    public FileIndexService(
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        IVectorStore vectorStore,
        RagOptions options,
        ILogger<FileIndexService> logger)
    {
        _embeddingGenerator = embeddingGenerator;
        _vectorStore = vectorStore;
        _options = options;
        _logger = logger;
    }

    private string DocumentsFolder =>
        string.IsNullOrWhiteSpace(_options.DocumentsFolder)
            ? Path.Combine(AppContext.BaseDirectory, "documents")
            : _options.DocumentsFolder;

    private string ManifestPath => Path.Combine(DocumentsFolder, ".rag-file-index.json");

    /// <summary>
    /// Scans the documents folder and (re)indexes only new or changed files. Cheap to call on every
    /// chat request: throttled to actually rescan at most once every
    /// <see cref="RagOptions.FileRescanIntervalSeconds"/> seconds, and within a scan, files whose
    /// content hash hasn't changed are skipped without re-reading or re-embedding them.
    /// </summary>
    /// <param name="force">Bypass the rescan throttle (used at startup and by the manual reindex endpoint).</param>
    public async Task EnsureIndexedAsync(bool force = false, CancellationToken ct = default)
    {
        if (!force && (DateTime.UtcNow - _lastScanUtc).TotalSeconds < _options.FileRescanIntervalSeconds)
            return;

        await _indexLock.WaitAsync(ct);
        try
        {
            if (!force && (DateTime.UtcNow - _lastScanUtc).TotalSeconds < _options.FileRescanIntervalSeconds)
                return;

            Directory.CreateDirectory(DocumentsFolder);
            LoadManifestIfNeeded();

            var documents = _vectorStore.GetCollection<Guid, DocumentChunk>(_options.DocumentsCollectionName);
            await documents.CreateCollectionIfNotExistsAsync();

            var extensions = _options.DocumentExtensions is { Length: > 0 }
                ? _options.DocumentExtensions
                : [".txt", ".md", ".pdf", ".docx"];

            var filesOnDisk = Directory.EnumerateFiles(DocumentsFolder, "*.*", SearchOption.AllDirectories)
                .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .ToList();

            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var manifestDirty = false;

            foreach (var filePath in filesOnDisk)
            {
                ct.ThrowIfCancellationRequested();
                seenPaths.Add(filePath);

                try
                {
                    var hash = await ComputeFileHashAsync(filePath, ct);

                    if (_manifest.TryGetValue(filePath, out var existing) && existing.ContentHash == hash)
                    {
                        continue; // Unchanged since last index - skip extraction and embedding entirely.
                    }

                    // New or modified file: drop any chunks from the previous version, then re-extract + re-embed.
                    if (existing is not null)
                    {
                        foreach (var oldChunkId in existing.ChunkIds)
                        {
                            await documents.DeleteAsync(oldChunkId);
                        }
                    }

                    var text = await ExtractTextAsync(filePath, ct);
                    var chunks = ChunkText(text, _options.DocumentChunkSize, _options.DocumentChunkOverlap);

                    var chunkIds = new List<Guid>();
                    for (var i = 0; i < chunks.Count; i++)
                    {
                        var chunk = new DocumentChunk
                        {
                            FilePath = filePath,
                            FileName = Path.GetFileName(filePath),
                            ChunkIndex = i,
                            Content = chunks[i],
                            ContentEmbedding = await _embeddingGenerator.GenerateVectorAsync(chunks[i])
                        };

                        await documents.UpsertAsync(chunk);
                        chunkIds.Add(chunk.Key);
                    }

                    _manifest[filePath] = new IndexedFileEntry
                    {
                        ContentHash = hash,
                        IndexedAtUtc = DateTime.UtcNow,
                        ChunkIds = chunkIds
                    };
                    manifestDirty = true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A corrupt/encrypted PDF or malformed docx shouldn't take down the whole scan
                    // (or the chat request that triggered it) - log and move on to the next file.
                    _logger.LogWarning(ex, "Skipping {FilePath}: failed to extract or index its text.", filePath);
                }
            }

            // Files that used to be indexed but are no longer on disk: drop their chunks too.
            foreach (var missingPath in _manifest.Keys.Where(p => !seenPaths.Contains(p)).ToList())
            {
                foreach (var chunkId in _manifest[missingPath].ChunkIds)
                {
                    await documents.DeleteAsync(chunkId);
                }

                _manifest.Remove(missingPath);
                manifestDirty = true;
            }

            if (manifestDirty)
            {
                await SaveManifestAsync(ct);
            }

            _lastScanUtc = DateTime.UtcNow;
        }
        finally
        {
            _indexLock.Release();
        }
    }

    /// <summary>Vector search over the indexed documents folder, no LLM call.</summary>
    public async Task<IReadOnlyList<DocumentMatchDto>> SearchDocumentsAsync(string query, int top, CancellationToken ct = default)
    {
        await EnsureIndexedAsync(ct: ct);

        var documents = _vectorStore.GetCollection<Guid, DocumentChunk>(_options.DocumentsCollectionName);
        var queryEmbedding = await _embeddingGenerator.GenerateVectorAsync(query);

        var results = documents.SearchEmbeddingAsync(queryEmbedding, top, new VectorSearchOptions<DocumentChunk>
        {
            VectorProperty = d => d.ContentEmbedding
        });

        var matches = new List<DocumentMatchDto>();
        await foreach (var result in results.WithCancellation(ct))
        {
            matches.Add(new DocumentMatchDto(
                result.Record.FileName,
                result.Record.FilePath,
                result.Record.ChunkIndex,
                result.Record.Content,
                Math.Round((result.Score ?? 0) * 100, 2)));
        }

        return matches;
    }

    private void LoadManifestIfNeeded()
    {
        if (_manifestLoaded) return;

        if (File.Exists(ManifestPath))
        {
            try
            {
                var json = File.ReadAllText(ManifestPath);
                _manifest = JsonSerializer.Deserialize<Dictionary<string, IndexedFileEntry>>(json)
                            ?? new Dictionary<string, IndexedFileEntry>();
            }
            catch
            {
                // Corrupt or unreadable manifest - fall back to a full re-index rather than crash.
                _manifest = new Dictionary<string, IndexedFileEntry>();
            }
        }

        _manifestLoaded = true;
    }

    private async Task SaveManifestAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(_manifest, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(ManifestPath, json, ct);
    }

    private static async Task<string> ComputeFileHashAsync(string filePath, CancellationToken ct)
    {
        await using var stream = File.OpenRead(filePath);
        var hashBytes = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hashBytes);
    }

    private static async Task<string> ExtractTextAsync(string filePath, CancellationToken ct)
    {
        var extension = Path.GetExtension(filePath).ToLowerInvariant();

        return extension switch
        {
            ".pdf" => ExtractPdfText(filePath),
            ".docx" => ExtractWordText(filePath),
            _ => await File.ReadAllTextAsync(filePath, ct)
        };
    }

    /// <summary>Extracts text from every page of a PDF using PdfPig (no external process/Python involved).</summary>
    private static string ExtractPdfText(string filePath)
    {
        using var document = PdfDocument.Open(filePath);

        var sb = new StringBuilder();
        foreach (var page in document.GetPages())
        {
            sb.AppendLine(page.Text);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Extracts paragraph text from a Word .docx file using DocumentFormat.OpenXml (Microsoft's own
    /// SDK). Legacy binary .doc is not supported - it predates the OOXML format PdfPig/OpenXml read.
    /// </summary>
    private static string ExtractWordText(string filePath)
    {
        using var wordDocument = WordprocessingDocument.Open(filePath, isEditable: false);
        var body = wordDocument.MainDocumentPart?.Document?.Body;
        if (body is null) return string.Empty;

        var paragraphs = body.Descendants<Paragraph>().Select(p => p.InnerText);
        return string.Join(Environment.NewLine, paragraphs);
    }

    private static List<string> ChunkText(string text, int chunkSize, int overlap)
    {
        var chunks = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return chunks;

        if (chunkSize <= 0) chunkSize = 1000;
        if (overlap < 0 || overlap >= chunkSize) overlap = 0;

        var start = 0;
        while (start < text.Length)
        {
            var length = Math.Min(chunkSize, text.Length - start);
            chunks.Add(text.Substring(start, length));

            if (start + length >= text.Length) break;
            start += chunkSize - overlap;
        }

        return chunks;
    }

    private sealed class IndexedFileEntry
    {
        public string ContentHash { get; set; } = "";
        public DateTime IndexedAtUtc { get; set; }
        public List<Guid> ChunkIds { get; set; } = new();
    }
}
