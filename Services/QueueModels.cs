namespace ComfyLauncher.Services;

public sealed record QueueEntry(int Number, string Id, int NodeCount)
{
    public string ShortId => Id.Length > 8 ? Id[..8] : Id;

    public string Title => $"#{Number}  {ShortId}  ·  {NodeCount} nodes";
}

public sealed record QueueSnapshot(IReadOnlyList<QueueEntry> Running, IReadOnlyList<QueueEntry> Pending);
