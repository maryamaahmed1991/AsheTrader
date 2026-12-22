using System.Text.Json;
using AsheTrader.Core.Ledger;
using AsheTrader.Core.Search;

namespace AsheTrader.Core.Tests;

public sealed class LedgerTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly LedgerPeriod Day = new(Start, Start.AddDays(1));
    private static LedgerBucket Bag(long quantity, string id = "1:0", uint item = 10155, ulong character = 1, string coverage = "complete")
        => new(id, character, "Alt@World", coverage, [new(item, false, quantity)]);
    private static LedgerBatch Capture(LedgerBook book, int minute, params LedgerBucket[] buckets)
    {
        var batch = book.Prepare("Account", Start.AddMinutes(minute), buckets)!;
        book.Apply(batch); return batch;
    }

    [Fact]
    public void OpeningStockIsNotIncomeAndReloadedChangesBalance()
    {
        var book = new LedgerBook(Guid.NewGuid());
        Capture(book, -1, Bag(100), Bag(1000, "1:2000", 1));
        Capture(book, 1, Bag(140), Bag(900, "1:2000", 1));
        Capture(book, 2, Bag(120), Bag(1200, "1:2000", 1));
        var rows = LedgerProjection.Build(book.Batches, Day);
        var item = rows.Single(r => r.Key.ItemId == 10155);
        Assert.Equal((100L, 0L, 40L, 20L, 120L, 20L), (item.Opening, item.AddedBaseline, item.Gained, item.Lost, item.Closing, item.Net));
        var gil = rows.Single(r => r.Key.ItemId == 1);
        Assert.Equal((300L, 100L, 1200L), (gil.Gained, gil.Lost, gil.Closing));
        Assert.Null(book.Prepare("Account", Start.AddMinutes(3), [Bag(120), Bag(1200, "1:2000", 1)]));
        var restored = new LedgerBook(book.Source);
        foreach (var b in book.Batches) restored.Apply(JsonSerializer.Deserialize<LedgerBatch>(JsonSerializer.Serialize(b, LedgerArchive.Json), LedgerArchive.Json)!);
        Assert.Equal(rows, LedgerProjection.Build(restored.Batches, Day));
    }

    [Fact]
    public void SparseReplayReconcilesChangesWithoutLosingUntouchedStorage()
    {
        var source = new LedgerBook(Guid.NewGuid());
        var destination = new LedgerBook(source.Source);
        var bags = Enumerable.Range(0, 1_200).Select(i => Bag(100, $"1:{i}")).ToArray();
        destination.Apply(Capture(source, 0, bags));
        bags[45] = Bag(80, "1:45");
        var change = Capture(source, 1, bags);
        Assert.Single(change.Buckets);
        Assert.Equal(-20, Assert.Single(change.Changes).Delta);
        Assert.Throws<InvalidDataException>(() => destination.ValidateNext(change with { At = Start }));
        Assert.Throws<InvalidDataException>(() => destination.ValidateNext(change with { Changes = [] }));
        Assert.Throws<InvalidDataException>(() => destination.ValidateNext(change with { Buckets = [bags[45], bags[45]] }));
        destination.Apply(change);
        bags[46] = Bag(120, "1:46", coverage: "expanded");
        var rebase = Capture(source, 2, bags);
        Assert.True(Assert.Single(rebase.Changes).Baseline);
        destination.Apply(rebase);
        Assert.Equal(1_200, destination.Buckets.Count);
        Assert.Null(destination.Prepare("Account", Start.AddMinutes(3), bags));
        Assert.Throws<InvalidDataException>(() => destination.Prepare("Account", Start.AddMinutes(3), bags[1..]));
    }

    [Fact]
    public void FirstObservationInsidePeriodIsBaseline()
    {
        var book = new LedgerBook(Guid.NewGuid()); Capture(book, 1, Bag(200));
        var row = Assert.Single(LedgerProjection.Build(book.Batches, Day));
        Assert.Equal((0L, 200L, 0L, 0L, 200L), (row.Opening, row.AddedBaseline, row.Gained, row.Lost, row.Closing));
    }

    [Fact]
    public void BagRetainerAndSaddlebagMovesDoNotCreateIncome()
    {
        var book = new LedgerBook(Guid.NewGuid());
        Capture(book, -1, Bag(100), Bag(0, "2:10000"), Bag(0, "1:4000"));
        var moved = Capture(book, 1, Bag(0), Bag(60, "2:10000"), Bag(40, "1:4000"));
        Assert.Empty(moved.Changes);
        var row = Assert.Single(LedgerProjection.Build(book.Batches, Day));
        Assert.Equal((100L, 0L, 0L), (row.Closing, row.Gained, row.Lost));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DiscoveryAndChangedCoverageRebaselineInsteadOfInventingLosses(bool newBucket)
    {
        var book = new LedgerBook(Guid.NewGuid());
        if (newBucket) Capture(book, -1, Bag(100));
        else Capture(book, -1, Bag(100), Bag(0, "2:10000", coverage: "partial"));
        Capture(book, 1, Bag(0), Bag(100, "2:10000"));
        var row = Assert.Single(LedgerProjection.Build(book.Batches, Day));
        Assert.Equal((100L, 0L, 0L), (row.Closing, row.Gained, row.Lost));
    }

    [Fact]
    public void MissingStorageCannotEraseStockAndTamperedSequenceCannotApply()
    {
        var book = new LedgerBook(Guid.NewGuid()); var first = Capture(book, -1, Bag(100), Bag(50, "2:10000"));
        Assert.Throws<InvalidDataException>(() => book.Prepare("Account", Start, [Bag(100)]));
        Assert.Throws<InvalidDataException>(() => book.Apply(first));
        var next = book.Prepare("Account", Start, [Bag(101), Bag(50, "2:10000")])!;
        Assert.Throws<InvalidDataException>(() => book.Apply(next with { Changes = [new(10155, false, 500, false)] }));
        Assert.Throws<InvalidDataException>(() => book.Apply(next with { Source = Guid.NewGuid() }));
        Assert.Equal(1, book.Sequence);
        Assert.Equal(150L, book.Buckets.Sum(b => b.Items.Sum(i => i.Quantity)));
    }

    [Fact]
    public void ConfirmedCrossAccountTransferIsExcludedFromCombinedGrossButNotSingleAccount()
    {
        var sender = new LedgerBook(Guid.NewGuid()); var receiver = new LedgerBook(Guid.NewGuid());
        Capture(sender, -1, Bag(100)); Capture(receiver, -1, Bag(20, "2:0", character: 2));
        var transfer = new LedgerTransfer(Guid.NewGuid(), 10155, false, 1, 2, 60, Start.AddMinutes(1));
        var outgoing = sender.Prepare("A", Start.AddMinutes(2), [Bag(40)], [transfer])!; sender.Apply(outgoing);
        var incoming = receiver.Prepare("B", Start.AddMinutes(3), [Bag(80, "2:0", character: 2)], [transfer])!; receiver.Apply(incoming);
        var row = Assert.Single(LedgerProjection.Build(sender.Batches.Concat(receiver.Batches), Day));
        Assert.Equal((120L, 0L, 0L, 60L), (row.Closing, row.Gained, row.Lost, row.MatchedInternal));
        Assert.Equal(60, Assert.Single(LedgerProjection.Build(sender.Batches, Day)).Lost);
        Assert.Null(sender.Prepare("A", Start.AddMinutes(4), [Bag(40)], [transfer]));
    }

    [Fact]
    public void UnverifiedOppositeChangesCancelNetButAreNotGuessedToBeTransfers()
    {
        var a = new LedgerBook(Guid.NewGuid()); var b = new LedgerBook(Guid.NewGuid());
        Capture(a, -1, Bag(100)); Capture(b, -1, Bag(0, "2:0", character: 2));
        Capture(a, 1, Bag(50)); Capture(b, 2, Bag(50, "2:0", character: 2));
        var row = Assert.Single(LedgerProjection.Build(a.Batches.Concat(b.Batches), Day));
        Assert.Equal((0L, 50L, 50L, 0L), (row.Net, row.Gained, row.Lost, row.MatchedInternal));
    }

    [Fact]
    public void EvidenceIsCappedToObservedChangesAndCannotCrossPeriodBoundary()
    {
        var a = new LedgerBook(Guid.NewGuid()); var b = new LedgerBook(Guid.NewGuid());
        Capture(a, -10, Bag(100)); Capture(b, -10, Bag(0, "2:0", character: 2));
        var t = new LedgerTransfer(Guid.NewGuid(), 10155, false, 1, 2, 60, Start.AddSeconds(-30));
        var sent = a.Prepare("A", Start.AddSeconds(-10), [Bag(40)], [t])!; a.Apply(sent);
        var received = b.Prepare("B", Start.AddMinutes(1), [Bag(50, "2:0", character: 2)], [t])!; b.Apply(received);
        var daily = Assert.Single(LedgerProjection.Build(a.Batches.Concat(b.Batches), Day));
        Assert.Equal(0, daily.MatchedInternal); Assert.Equal(50, daily.Gained);
        var whole = Assert.Single(LedgerProjection.Build(a.Batches.Concat(b.Batches), new(Start.AddHours(-1), Day.End)));
        Assert.Equal((50L, 10L, 0L), (whole.MatchedInternal, whole.Lost, whole.Gained));
    }

    [Fact]
    public void DailyBoundariesUseLocalDstAndMonthsUseCalendarBoundaries()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        Assert.Equal(23, (LedgerPeriod.Create(new(2026, 3, 8), false, zone).End - LedgerPeriod.Create(new(2026, 3, 8), false, zone).Start).TotalHours);
        Assert.Equal(25, (LedgerPeriod.Create(new(2026, 11, 1), false, zone).End - LedgerPeriod.Create(new(2026, 11, 1), false, zone).Start).TotalHours);
        var leap = LedgerPeriod.Create(new(2024, 2, 15), true, TimeZoneInfo.Utc);
        Assert.Equal(29, (leap.End - leap.Start).TotalDays);
        var book = new LedgerBook(Guid.NewGuid()); Capture(book, -1, Bag(1)); Capture(book, 0, Bag(2)); Capture(book, 1440, Bag(3));
        Assert.Equal(2, Assert.Single(LedgerProjection.Build(book.Batches, Day)).Closing);
    }

    [Fact]
    public void SavedListSelectionRoundTripsWithoutChangingRecordedHistory()
    {
        var book = new LedgerBook(Guid.NewGuid()); Capture(book, -1, Bag(3));
        var one = new SavedItemSearch { Name = "Fuel", Query = "ceruleum" };
        var two = new SavedItemSearch { Name = "Workshop", Query = "coke, sap" };
        var p = new LedgerPreferences { Lists = [one, two], SelectedList = one.Id, Query = one.Query };
        p.SelectedList = two.Id; p.Query = two.Query;
        var restored = JsonSerializer.Deserialize<LedgerPreferences>(JsonSerializer.Serialize(p))!; restored.Normalize();
        Assert.Equal(two.Id, restored.SelectedList); Assert.Equal("coke, sap", restored.Query);
        restored.Lists.RemoveAll(l => l.Id == two.Id); restored.Normalize();
        Assert.Null(restored.SelectedList); Assert.Equal(3, Assert.Single(LedgerProjection.Build(book.Batches, Day)).Closing);
    }

    [Fact]
    public void ArchiveRoundTripsAndRefusesOverwriteOrCorruptHistory()
    {
        var root = Path.Combine(Path.GetTempPath(), "ashe-ledger-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var archive = new LedgerArchive(root); var book = new LedgerBook(Guid.NewGuid());
            archive.Append(Capture(book, -1, Bag(10))); archive.Append(Capture(book, 1, Bag(12)));
            Assert.Equal(LedgerProjection.Build(book.Batches, Day), LedgerProjection.Build(archive.Load()[book.Source].Batches, Day));
            Assert.Throws<InvalidDataException>(() => archive.Append(book.Batches[0]));
            File.WriteAllText(archive.PathFor(book.Source, 2), "corrupt");
            Assert.Throws<JsonException>(() => archive.Load());
            Assert.Equal("corrupt", File.ReadAllText(archive.PathFor(book.Source, 2)));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static ulong[] Record(uint container, uint slot, uint item = 0, uint quantity = 0, ulong owner = 1, bool hq = false)
    {
        var r = new ulong[25]; r[20] = container; r[22] = slot; r[2] = item; r[3] = quantity; r[23] = owner; r[6] = hq ? 1UL : 0UL; return r;
    }
    private static List<ulong[]> Bags(bool retainer = false) => Enumerable.Range(0, retainer ? 5 : 4)
        .SelectMany(c => Enumerable.Range(0, 35).Select(s => Record((uint)(c + (retainer ? 10000 : 0)), (uint)s))).ToList();

    [Fact]
    public void ParserIncludesGilPremiumSaddlebagsAndHqButExcludesSharedStorage()
    {
        var records = Bags(); records[0] = Record(0, 0, 10155, 9); records[1] = Record(0, 1, 10155, 7, hq: true);
        records.Add(Record(2000, 0, 1, 555)); records.Add(Record(4100, 0, 10155, 20)); records.Add(Record(20000, 0, 10155, 999, owner: 999));
        var buckets = LedgerCacheParser.Read(1, 1, "Alt", records, false);
        Assert.Equal(6, buckets.Length); Assert.Equal(555, buckets.SelectMany(b => b.Items).Single(i => i.ItemId == 1).Quantity);
        Assert.Equal(29, buckets.SelectMany(b => b.Items).Where(i => i.ItemId == 10155 && !i.HighQuality).Sum(i => i.Quantity));
        Assert.Equal(7, buckets.SelectMany(b => b.Items).Single(i => i.HighQuality).Quantity);
        var zero = records.Select(r => r.ToArray()).ToList(); zero.First(r => r[20] == 2000)[3] = 0;
        var cleared = LedgerCacheParser.Read(1, 1, "Alt", zero, false);
        Assert.Equal(buckets.Single(b => b.Id == "1:2000").Coverage, cleared.Single(b => b.Id == "1:2000").Coverage);
    }

    [Fact]
    public void ParserRejectsIncompleteForeignAndConflictingSlots()
    {
        var records = Bags(); records.RemoveAt(0);
        Assert.Throws<InvalidDataException>(() => LedgerCacheParser.Read(1, 1, "Alt", records, false));
        records = Bags(); records[0] = Record(0, 0, 1, 10, owner: 2);
        Assert.Throws<InvalidDataException>(() => LedgerCacheParser.Read(1, 1, "Alt", records, false));
        records = Bags(); records.Add(Record(0, 0, 1, 10));
        Assert.Throws<InvalidDataException>(() => LedgerCacheParser.Read(1, 1, "Alt", records, false));
        Assert.Equal(5, LedgerCacheParser.Read(1, 1, "Alt", Bags(true), true).Length);
    }

    [Fact]
    public void SyncPagesMustMatchIdentitySequenceOrderAndBounds()
    {
        var source = Guid.NewGuid(); var b = new LedgerPageBuffer(source, 1);
        Assert.Null(b.Append(new(source, 1, 0, 2, "hello")));
        Assert.Equal("helloworld", b.Append(new(source, 1, 1, 2, "world")));
        foreach (var bad in new[] { new LedgerPage(Guid.NewGuid(), 1, 0, 1, "x"), new(source, 2, 0, 1, "x"),
            new(source, 1, 1, 2, "x"), new(source, 1, 0, 1001, "x"), new(source, 1, 0, 1, new string('x', 24001)) })
            Assert.Throws<InvalidDataException>(() => new LedgerPageBuffer(source, 1).Append(bad));
        b = new(source, 1); b.Append(new(source, 1, 0, 3, "x"));
        Assert.Throws<InvalidDataException>(() => b.Append(new(source, 1, 1, 2, "x")));
    }
}
