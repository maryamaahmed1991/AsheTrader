using System.Threading.Channels;
using AsheTrader.Core.Networking;
using AsheTrader.Core.Store;

namespace AsheTrader.Core.Tests.Networking;

public sealed class HostedWorkflowSessionTests
{
    [Theory]
    [InlineData(0, true, 250)]
    [InlineData(180, true, 70)]
    [InlineData(600, true, 0)]
    [InlineData(180, false, 320)]
    [InlineData(600, false, 0)]
    public void HttpLatencyConsumesPollingInterval(long elapsed, bool active, int expected) =>
        Assert.Equal(expected, HostedWorkflowSession.PollDelay(elapsed, active));

    [Theory]
    [InlineData(1, 1000)]
    [InlineData(2, 2000)]
    [InlineData(3, 4000)]
    [InlineData(4, 8000)]
    [InlineData(30, 8000)]
    public void FailuresBackOffInsteadOfFloodingService(int failures, int expected) =>
        Assert.Equal(expected, HostedWorkflowSession.RetryDelay(failures));

    private sealed record Call(long Cursor, PeerMessage[] Messages, TaskCompletionSource<FriendExchange> Reply);
    private static PeerMessage Message() => new("test", Guid.NewGuid(), null, "{}");
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task QueuedDuringExchangeSurvivesAcknowledgementAndShutdownCancelsInFlight()
    {
        var calls = Channel.CreateUnbounded<Call>();
        using var session = new HostedWorkflowSession(async (cursor, messages, token) =>
        {
            var reply = new TaskCompletionSource<FriendExchange>(TaskCreationOptions.RunContinuationsAsynchronously);
            await calls.Writer.WriteAsync(new(cursor, messages, reply), token);
            return await reply.Task.WaitAsync(token);
        });
        var first = await calls.Reader.ReadAsync().AsTask().WaitAsync(Deadline);
        var a = Message();
        session.Send(a, session.Connection);
        first.Reply.SetResult(new([]));
        var second = await calls.Reader.ReadAsync().AsTask().WaitAsync(Deadline);
        Assert.Equal(a, Assert.Single(second.Messages));
        var b = Message();
        session.Send(b, session.Connection);
        var incoming = Message();
        second.Reply.SetResult(new([new(17, incoming)]));
        var third = await calls.Reader.ReadAsync().AsTask().WaitAsync(Deadline);
        Assert.Equal(17, third.Cursor);
        Assert.Equal(b, Assert.Single(third.Messages));
        Assert.True(session.Receive(out var received, session.Connection));
        Assert.Equal(incoming, received);
        Assert.False(session.Receive(out _, session.Connection));
        Assert.Throws<InvalidOperationException>(() => session.Send(Message(), Guid.NewGuid()));
        session.Dispose();
        await session.Completion.WaitAsync(Deadline);
        Assert.False(session.Connected);
        Assert.Throws<InvalidOperationException>(() => session.Send(Message(), null));
    }

    [Fact]
    public async Task InvalidResponseDoesNotPartiallyAcknowledgeOrLoseOutgoingMessages()
    {
        var calls = Channel.CreateUnbounded<Call>();
        using var session = new HostedWorkflowSession(async (cursor, messages, token) =>
        {
            var reply = new TaskCompletionSource<FriendExchange>(TaskCreationOptions.RunContinuationsAsynchronously);
            await calls.Writer.WriteAsync(new(cursor, messages, reply), token);
            return await reply.Task.WaitAsync(token);
        });
        var first = await calls.Reader.ReadAsync().AsTask().WaitAsync(Deadline);
        var a = Message();
        session.Send(a, null);
        first.Reply.SetResult(new([]));
        var second = await calls.Reader.ReadAsync().AsTask().WaitAsync(Deadline);
        var incoming = Message();
        second.Reply.SetResult(new([new(17, incoming), new(16, Message())]));
        var retry = await calls.Reader.ReadAsync().AsTask().WaitAsync(Deadline);
        Assert.Equal(0, retry.Cursor);
        Assert.Equal(a, Assert.Single(retry.Messages));
        Assert.False(session.Receive(out _, null));
        retry.Reply.SetResult(new([new(17, incoming)]));
        var next = await calls.Reader.ReadAsync().AsTask().WaitAsync(Deadline);
        Assert.Equal(17, next.Cursor);
        Assert.Empty(next.Messages);
        Assert.True(session.Receive(out var received, null));
        Assert.Equal(incoming, received);
        Assert.False(session.Receive(out _, null));
        session.Dispose();
        await session.Completion.WaitAsync(Deadline);
    }
}
