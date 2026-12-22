using System.Security.Cryptography;
using System.Text;

namespace AsheTrader.Core.Ledger;

public static class LedgerCacheParser
{
    private static readonly string FullPage = Coverage(Enumerable.Range(0, 35).Select(i => (uint)i));
    private static string Coverage(IEnumerable<uint> slots) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", slots))));

    // Explicit personal storage allowlist. Shared FC, house, inspect and ephemeral
    // UI inventories are excluded. Gil is item 1 in currency / retainer-gil pages.
    public static bool Includes(uint c) => c <= 3 || c is 1000 or 2000 or 2001 or 2500 or 2501
        or >= 3200 and <= 3209 or 3300 or 3400 or 3500 or 4000 or 4001 or 4100 or 4101
        or >= 10000 and <= 10006 or 11000 or 12000 or 12001 or 12002;

    public static LedgerBucket[] Read(ulong owner, ulong character, string label, IEnumerable<ulong[]> records, bool retainer)
    {
        var slots = new Dictionary<(uint Container, uint Slot), (uint Item, uint Quantity, bool Hq)>();
        foreach (var r in records)
        {
            if (r == null || r.Length < 25 || r[20] > uint.MaxValue || r[22] > 100_000 || r[2] > uint.MaxValue || r[3] > uint.MaxValue)
                throw new InvalidDataException("Allagan Tools returned an incompatible ledger record.");
            var container = (uint)r[20]; if (!Includes(container)) continue;
            var empty = r[2] == 0 && r[3] == 0;
            if (r[23] != owner && !(empty && r[23] == 0) || r[2] == 0 && r[3] != 0)
                throw new InvalidDataException("Allagan Tools returned an invalid ledger owner or quantity.");
            var key = (container, (uint)r[22]); var value = ((uint)r[2], (uint)r[3], (r[6] & 1) != 0);
            if (slots.TryGetValue(key, out var old) && old != value) throw new InvalidDataException("Conflicting ledger inventory slots.");
            slots[key] = value;
        }
        var first = retainer ? 10000U : 0U; var pages = retainer ? 5U : 4U;
        for (var c = first; c < first + pages; c++)
            if (Enumerable.Range(0, 35).Any(s => !slots.ContainsKey((c, (uint)s))))
                throw new InvalidDataException($"No complete cached bags for {label}; ledger retained its previous balance.");
        return slots.GroupBy(p => p.Key.Container).Select(group =>
        {
            // Keys are unique. Almost every bag is the same complete 0..34 page.
            var coverage = group.Count() == 35 && group.All(s => s.Key.Slot < 35)
                ? FullPage : Coverage(group.Select(s => s.Key.Slot).Order());
            var amounts = group.Where(p => p.Value.Item != 0 && p.Value.Quantity != 0)
                .GroupBy(p => (p.Value.Item, p.Value.Hq)).Select(g => new LedgerAmount(g.Key.Item, g.Key.Hq,
                    g.Sum(p => (long)p.Value.Quantity))).ToArray();
            return new LedgerBucket($"{owner}:{group.Key}", character, label, coverage, amounts);
        }).ToArray();
    }
}
