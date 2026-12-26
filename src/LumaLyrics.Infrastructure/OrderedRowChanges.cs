namespace LumaLyrics.Infrastructure;

public enum OrderedRowChangeKind { Remove, Insert, Move }
public readonly record struct OrderedRowChange(OrderedRowChangeKind Kind, int Index, int From = -1);

// Plan only against the complete immutable value (including action/status
// metadata), not just a track ID. Operations use the current list indices.
public static class OrderedRowChanges
{
    public static IReadOnlyList<OrderedRowChange> Plan<T>(IReadOnlyList<T> previous, IReadOnlyList<T> next)
    {
        if (previous.SequenceEqual(next)) return [];
        var changes = new List<OrderedRowChange>();
        var rows = previous.ToList();
        var wanted = next.ToHashSet();
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            if (wanted.Contains(rows[i])) continue;
            rows.RemoveAt(i);
            changes.Add(new(OrderedRowChangeKind.Remove, i));
        }
        for (int i = 0; i < next.Count; i++)
        {
            if (i < rows.Count && EqualityComparer<T>.Default.Equals(rows[i], next[i])) continue;
            int from = i < rows.Count ? rows.IndexOf(next[i], i) : -1;
            if (from >= 0)
            {
                var row = rows[from];
                rows.RemoveAt(from);
                rows.Insert(i, row);
                changes.Add(new(OrderedRowChangeKind.Move, i, from));
            }
            else
            {
                rows.Insert(i, next[i]);
                changes.Add(new(OrderedRowChangeKind.Insert, i));
            }
        }
        for (int i = rows.Count - 1; i >= next.Count; i--)
            changes.Add(new(OrderedRowChangeKind.Remove, i));
        return changes;
    }
}
