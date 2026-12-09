using Acaia.Sdk.Support;

namespace Acaia.Sdk.Tests;

public sealed class BroadcasterTests
{
    [Fact]
    public async Task DeliversValuesToEverySubscriber()
    {
        var broadcaster = new Broadcaster<int>();
        var first = Async.Collect(broadcaster.Stream());
        var second = Async.Collect(broadcaster.Stream());
        Assert.Equal(2, broadcaster.SubscriberCount);
        broadcaster.Send(1);
        broadcaster.Send(2);
        broadcaster.Finish();
        Assert.Equal([1, 2], await first);
        Assert.Equal([1, 2], await second);
    }

    [Fact]
    public async Task ANewSubscriberReceivesTheLatestValueFirst()
    {
        var broadcaster = new Broadcaster<int>();
        broadcaster.Send(1);
        broadcaster.Send(2);
        var late = Async.Collect(broadcaster.Stream());
        broadcaster.Send(3);
        broadcaster.Finish();
        Assert.Equal([2, 3], await late);
    }

    [Fact]
    public async Task ReplaysAsManyRecentValuesAsAskedFor()
    {
        var broadcaster = new Broadcaster<int>(3);
        foreach (var value in Enumerable.Range(1, 5))
        {
            broadcaster.Send(value);
        }
        var late = Async.Collect(broadcaster.Stream());
        broadcaster.Send(6);
        broadcaster.Finish();
        Assert.Equal([3, 4, 5, 6], await late);
        Assert.Equal([4, 5, 6], await Async.Collect(broadcaster.Stream()));
    }

    [Fact]
    public async Task SubscribingAfterFinishYieldsTheLatestValueAndEnds()
    {
        var broadcaster = new Broadcaster<int>();
        broadcaster.Send(7);
        broadcaster.Finish();
        broadcaster.Send(8);
        Assert.Equal([7], await Async.Collect(broadcaster.Stream()));
        Assert.Equal(0, broadcaster.SubscriberCount);
    }

    [Fact]
    public async Task ACancelledSubscriberIsRemoved()
    {
        var broadcaster = new Broadcaster<int>();
        using var cancellation = new CancellationTokenSource();
        var reader = Async.Collect(broadcaster.Stream(cancellation.Token));
        Assert.Equal(1, broadcaster.SubscriberCount);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader);
        Assert.Equal(0, broadcaster.SubscriberCount);
    }

    [Fact]
    public async Task AnEnumerationThatStopsEarlyIsRemoved()
    {
        var broadcaster = new Broadcaster<int>();
        broadcaster.Send(1);
        await foreach (var value in broadcaster.Stream())
        {
            Assert.Equal(1, value);
            break;
        }
        Assert.Equal(0, broadcaster.SubscriberCount);
    }

    [Fact]
    public async Task ASlowSubscriberKeepsTheNewestValues()
    {
        var broadcaster = new Broadcaster<int>();
        var slow = broadcaster.Stream().GetAsyncEnumerator();
        // The first step opens the subscription and receives the first value.
        broadcaster.Send(0);
        Assert.True(await slow.MoveNextAsync());
        var count = Broadcaster<int>.BufferSize + 10;
        foreach (var value in Enumerable.Range(1, count))
        {
            broadcaster.Send(value);
        }
        broadcaster.Finish();
        var received = new List<int>();
        while (await slow.MoveNextAsync())
        {
            received.Add(slow.Current);
        }
        await slow.DisposeAsync();
        Assert.Equal(Broadcaster<int>.BufferSize, received.Count);
        Assert.Equal(count, received[^1]);
    }
}
