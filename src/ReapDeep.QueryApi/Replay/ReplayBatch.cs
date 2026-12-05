namespace ReapDeep.QueryApi.Replay;

public readonly record struct ReplayBatchSelection(List<ReplayRepository.ReplayChunkRecord> Selected, int? NextSeq);

public static class ReplayBatch
{
    public static ReplayBatchSelection Select(IReadOnlyList<ReplayRepository.ReplayChunkRecord> chunks, int maxBytes, int maxChunks)
    {
        var selected = new List<ReplayRepository.ReplayChunkRecord>(Math.Min(chunks.Count, maxChunks));
        var total = 0L;
        foreach (var chunk in chunks)
        {
            if (selected.Count >= maxChunks) break;
            if (selected.Count > 0 && total + chunk.SizeBytes > maxBytes) break;
            selected.Add(chunk);
            total += chunk.SizeBytes;
        }
        var next = chunks.Count > selected.Count ? chunks[selected.Count].Seq : (int?)null;
        return new ReplayBatchSelection(selected, next);
    }
}
