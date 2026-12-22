namespace AsheTrader.Core.Ui;

/// <summary>
/// One derived view for an immediate-mode panel. Use immutable inputs (such as a
/// replaced API response array) and include all filters that affect the result.
/// </summary>
public sealed class SnapshotView<TKey, TResult>(Func<TKey, TResult> project)
{
    private TKey? previous;
    private TResult? result;
    private bool ready;

    public TResult Get(TKey key)
    {
        if (ready && EqualityComparer<TKey>.Default.Equals(previous!, key)) return result!;
        var next = project(key);
        previous = key;
        result = next;
        ready = true;
        return next;
    }
}
