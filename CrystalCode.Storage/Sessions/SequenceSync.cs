using CrystalCode.Storage.Sessions.Interfaces;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions;

/// <summary>
/// Brings an ordered table in line with a new list by rewriting only the rows
/// from the first one whose digest differs. A transcript that grew by a turn
/// writes that turn; one that was compacted rewrites from the compaction point.
/// </summary>
internal static class SequenceSync
{
    /// <param name="set">The table.</param>
    /// <param name="scope">The rows of this list, without ordering.</param>
    /// <param name="rows">The new list, with positions and digests already set.</param>
    public static void Apply<T>(DbSet<T> set, IQueryable<T> scope, IReadOnlyList<T> rows)
        where T : class, ISequenceRow
    {
        var stored = scope.OrderBy(row => row.Position).Select(row => row.Hash).ToList();
        var keep = 0;
        while (keep < stored.Count && keep < rows.Count && stored[keep] == rows[keep].Hash)
        {
            keep++;
        }

        if (stored.Count > keep)
        {
            var from = keep;
            scope.Where(row => row.Position >= from).ExecuteDelete();
        }

        for (var index = keep; index < rows.Count; index++)
        {
            set.Add(rows[index]);
        }
    }
}
