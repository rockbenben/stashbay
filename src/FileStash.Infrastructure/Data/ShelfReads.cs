using System.Text.Json;
using Dapper;
using FileStash.Core.Models;

namespace FileStash.Infrastructure.Data;

public sealed partial class StashItemRepository
{
    public async Task<IReadOnlyList<(StashGroup Group, ShelfSummary Summary)>> GetSummariesAsync(CancellationToken ct)
    {
        await using var connection = await _connectionFactory.OpenAsync(ct);
        using var transaction = connection.BeginTransaction(deferred: true);
        // Files have exactly one entry. Folders can also contain empty directories,
        // which count on the floating window but not in FileCount.
        using var rows = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT Id, Name, Note, IsPinned, SortOrder, CreatedAt, UpdatedAt, ClosedAt, Kind
            FROM StashGroup ORDER BY IsPinned DESC, SortOrder, Name;
            SELECT g.Id AS GroupId, g.Revision, count(i.Id) AS ItemCount,
                   coalesce(sum(i.FileCount), 0) AS FileCount,
                   coalesce(sum(CASE WHEN i.Kind = 0 THEN 1 WHEN i.Kind = 1 THEN
                       (SELECT count(*) FROM StashEntry e WHERE e.ItemId = i.Id) ELSE 0 END), 0) AS EntryCount,
                   coalesce(sum(i.TotalSize), 0) AS TotalBytes,
                   CASE WHEN count(i.Id) = 1 AND i.Kind = 0 THEN i.DisplayName END AS SingleFileName
            FROM StashGroup g LEFT JOIN StashItem i ON i.GroupId = g.Id
            GROUP BY g.Id;
            SELECT GroupId, GitRepoRoot, count(*) FROM StashItem
            WHERE GitRepoRoot IS NOT NULL AND GitRepoRoot <> ''
            GROUP BY GroupId, GitRepoRoot ORDER BY min(AddedAt);
            """, transaction: transaction, cancellationToken: ct));
        var groups = await rows.ReadAsync<StashGroup>();
        var summaries = (await rows.ReadAsync<ShelfSummary>()).ToDictionary(row => row.GroupId);
        var roots = await rows.ReadAsync<(string GroupId, string Root, int Count)>();
        foreach (var group in roots.GroupBy(row => row.GroupId))
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in group)
                counts[row.Root] = counts.GetValueOrDefault(row.Root) + row.Count;
            summaries[group.Key] = summaries[group.Key] with { Repositories = counts };
        }
        transaction.Commit();
        return groups.Select(group => (group, summaries[group.Id])).ToArray();
    }

    public async Task<StashSnapshot?> CaptureAsync(string groupId, long? revision, CancellationToken ct,
        IReadOnlyList<string>? itemIds = null)
    {
        await using var connection = await _connectionFactory.OpenAsync(ct);
        using var transaction = connection.BeginTransaction(deferred: true);
        var args = new { GroupId = groupId, Ids = itemIds is null ? null : JsonSerializer.Serialize(itemIds) };
        var filter = itemIds is null ? "" : "AND i.Id IN (SELECT value FROM json_each(@Ids))";
        if (revision.HasValue && await connection.ExecuteScalarAsync<long?>(new CommandDefinition(
                "SELECT Revision FROM StashGroup WHERE Id = @GroupId", args, transaction, cancellationToken: ct)) != revision)
            return null;

        using var rows = await connection.QueryMultipleAsync(new CommandDefinition($"""
            SELECT {SelectColumns} FROM StashItem i WHERE i.GroupId = @GroupId {filter} ORDER BY AddedAt;
            SELECT e.* FROM StashEntry e JOIN StashItem i ON i.Id = e.ItemId
            WHERE i.GroupId = @GroupId {filter} ORDER BY e.ItemId, e.RelativePath;
            """, args, transaction, cancellationToken: ct));
        var items = (await rows.ReadAsync<StashItem>()).AsList();
        var entries = await rows.ReadAsync<StashEntry>();
        transaction.Commit();
        return new StashSnapshot(items, entries.ToLookup(entry => entry.ItemId));
    }
}
