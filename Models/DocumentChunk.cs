using Microsoft.Extensions.VectorData;

namespace RAGMovieAppSK.Models;

/// <summary>
/// One chunk of text extracted from a file in the configured documents folder. Stored in its own
/// Qdrant collection (separate from "movies"), using the same embedding model/dimensions so a single
/// query embedding can be searched against both collections.
/// </summary>
public class DocumentChunk
{
    [VectorStoreRecordKey]
    public Guid Key { get; set; } = Guid.NewGuid();

    [VectorStoreRecordData]
    public string FilePath { get; set; } = null!;

    [VectorStoreRecordData]
    public string FileName { get; set; } = null!;

    [VectorStoreRecordData]
    public int ChunkIndex { get; set; }

    [VectorStoreRecordData]
    public string Content { get; set; } = null!;

    [VectorStoreRecordVector(768, DistanceFunction = DistanceFunction.CosineSimilarity)]
    public ReadOnlyMemory<float>? ContentEmbedding { get; set; }
}
