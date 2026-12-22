using AsheTrader.Workflow;

namespace AsheTrader.Core.Tests.Jobs;

public sealed class WorkerRecordIndexTests
{
    [Fact]
    public void OnlyUnresolvedTradesBlockAndCancellationRemainsJobScoped()
    {
        var index = new WorkerRecordIndex();
        var id = Guid.NewGuid();
        WorkerRecord Record(WorkerCommandKind kind, Guid job) => new()
        {
            Command = new() { Id = Guid.NewGuid(), Kind = kind, JobId = job },
        };
        for (var i = 0; i < 10_000; i++) index.Add(Record(WorkerCommandKind.Game, Guid.NewGuid()));
        Assert.False(index.HasUnresolvedTrade([]));
        var pending = Record(WorkerCommandKind.ReceiveBatch, id);
        index.Add(pending);
        Assert.True(index.HasUnresolvedTrade([]));
        Assert.False(index.HasUnresolvedTrade([], id));
        Assert.False(index.HasUnresolvedTrade([pending.Command.Id]));
        var other = Record(WorkerCommandKind.SendBatch, Guid.NewGuid());
        other.Response = new() { Ambiguous = true };
        index.Add(other);
        Assert.True(index.HasUnresolvedTrade([], id));
        other.Response = new() { Success = true };
        index.UpdateTrade(other);
        Assert.False(index.HasUnresolvedTrade([], id));
        Assert.True(index.HasUnresolvedTrade([]));
        pending.Response = new() { NeverStarted = true };
        index.UpdateTrade(pending);
        Assert.False(index.HasUnresolvedTrade([]));
        Assert.Same(pending, Assert.Single(index.ForJob(id)));
    }
}
