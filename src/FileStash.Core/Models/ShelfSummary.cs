namespace FileStash.Core.Models;

public sealed record ShelfSummary
{
    public string GroupId { get; init; } = "";
    public long Revision { get; init; }
    public int ItemCount { get; init; }
    public int FileCount { get; init; }
    public int EntryCount { get; init; }
    public long TotalBytes { get; init; }
    public string? SingleFileName { get; init; }
    public IReadOnlyDictionary<string, int> Repositories { get; init; } =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Items and their ordered entries from one database read transaction.</summary>
public sealed record StashSnapshot(IReadOnlyList<StashItem> Items, ILookup<string, StashEntry> Entries);
