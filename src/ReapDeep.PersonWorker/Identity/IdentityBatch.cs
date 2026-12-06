namespace ReapDeep.PersonWorker.Identity;

public enum MessageKind
{
    Identity,
    Single,
    Ignored,
}

public sealed record IdentitySegment(bool Shared, int Start, int Count);

public static class IdentityBatch
{
    public static IReadOnlyList<IdentitySegment> Segments(IReadOnlyList<MessageKind> kinds)
    {
        var segments = new List<IdentitySegment>();
        var start = -1;
        for (var i = 0; i < kinds.Count; i++)
        {
            switch (kinds[i])
            {
                case MessageKind.Identity:
                    if (start < 0) start = i;
                    break;
                case MessageKind.Ignored:
                    break;
                default:
                    if (start >= 0)
                    {
                        segments.Add(new IdentitySegment(true, start, i - start));
                        start = -1;
                    }
                    segments.Add(new IdentitySegment(false, i, 1));
                    break;
            }
        }
        if (start >= 0) segments.Add(new IdentitySegment(true, start, kinds.Count - start));
        return segments;
    }
}
