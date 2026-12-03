using AsheTrader.Workflow;
using Newtonsoft.Json;

namespace AsheTrader.Core.Tests.Jobs;

public sealed class WorkerJournalStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ashe-journal-" + Guid.NewGuid());
    private string PathName => Path.Combine(directory, "worker-journal.json");
    private static WorkerRecord Record() => new() { Command = new() { Id = Guid.NewGuid() }, Fingerprint = "intent" };

    [Fact]
    public void LegacyAndNewOutcomesSurviveReloadWithoutRewritingLegacy()
    {
        Directory.CreateDirectory(directory);
        var old = Record();
        var json = JsonConvert.SerializeObject(new Dictionary<Guid, WorkerRecord> { [old.Command.Id] = old });
        File.WriteAllText(PathName, json);
        var store = new WorkerJournalStore(PathName);
        var records = store.Load();
        Assert.Single(records);
        old.Response = new() { CommandId = old.Command.Id, Success = true, Quantity = 4995 };
        store.Save(old);
        var fresh = Record(); store.Save(fresh);
        Assert.Equal(json, File.ReadAllText(PathName));
        records = new WorkerJournalStore(PathName).Load();
        Assert.Equal(2, records.Count);
        Assert.Equal(4995U, records[old.Command.Id].Response!.Quantity);
        Assert.Null(records[fresh.Command.Id].Response);
    }

    [Fact]
    public void ConcurrentWriterCannotOverwriteOrCreateSameOperation()
    {
        var first = new WorkerJournalStore(PathName); first.Load();
        var second = new WorkerJournalStore(PathName); second.Load();
        var record = Record(); first.Save(record);
        Assert.Throws<IOException>(() => second.Save(record));
        second.Load();
        record.Response = new() { CommandId = record.Command.Id, Success = true };
        first.Save(record);
        Assert.Throws<IOException>(() => second.Save(record));
        Assert.True(new WorkerJournalStore(PathName).Load()[record.Command.Id].Response!.Success);
    }

    [Fact]
    public void CorruptRecordBlocksLoadAndFurtherWrites()
    {
        var store = new WorkerJournalStore(PathName); store.Load();
        var record = Record(); store.Save(record);
        File.WriteAllText(Path.Combine(directory, "worker-records", $"{record.Command.Id:N}.json"), "null");
        Assert.Throws<InvalidDataException>(() => store.Load());
        Assert.Throws<InvalidOperationException>(() => store.Save(record));
    }

    [Fact]
    public void SaveOnlyTouchesTheChangedOperation()
    {
        var store = new WorkerJournalStore(PathName); store.Load();
        var first = Record(); var second = Record(); store.Save(first); store.Save(second);
        var path = Path.Combine(directory, "worker-records", $"{first.Command.Id:N}.json");
        var stamp = DateTime.UtcNow.AddDays(-1); File.SetLastWriteTimeUtc(path, stamp);
        second.Response = new() { CommandId = second.Command.Id, Unchanged = true };
        store.Save(second);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
