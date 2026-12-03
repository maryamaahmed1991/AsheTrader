using System.Text;

namespace AsheTrader.Core.Ledger;

public sealed record LedgerPage(Guid Source, long Sequence, int Index, int Count, string Text);
public sealed class LedgerPageBuffer(Guid source, long sequence)
{
    private readonly StringBuilder text = new();
    private int index, count;
    public string? Append(LedgerPage page)
    {
        if (page.Source != source || page.Sequence != sequence || page.Index != index || page.Count is < 1 or > 1000
            || page.Text == null || page.Text.Length > 24_000 || page.Index >= page.Count || index > 0 && page.Count != count)
            throw new InvalidDataException("Invalid ledger history page.");
        count = page.Count; index++; text.Append(page.Text);
        return index == count ? text.ToString() : null;
    }
}
