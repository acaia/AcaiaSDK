using Acaia.Sdk.Session;

namespace Acaia.Sdk.Tests;

/// <summary>A write that never finishes ends the connection instead of holding back every later command.</summary>
public sealed class AcaiaScaleWriteTimeoutTests
{
    /// <summary>A short write timeout, and a liveness timeout that the tests cannot reach.</summary>
    private static readonly SessionTiming Timing = TestScales.Fast with { WriteTimeout = 100 };

    private readonly FakeLink link = new();

    [Fact]
    public async Task AWriteThatNeverFinishesEndsTheAttempt()
    {
        await using var scale = TestScales.Create(link, Timing);
        link.StallWrites();
        // Well before the liveness timeout, which would also end the attempt.
        var error = await Assert.ThrowsAsync<AcaiaException>(() => scale.StartAsync(CancellationToken.None).WaitAsync(Async.Timeout));
        Assert.Equal(AcaiaErrorKind.ConnectionLost, error.Kind);
        Assert.True(link.IsClosed);
    }

    [Fact]
    public async Task AWriteThatNeverFinishesEndsTheConnection()
    {
        await using var scale = TestScales.Create(link, Timing);
        link.Push(SampleFrames.Event);
        await scale.StartAsync(CancellationToken.None);
        link.StallWrites();
        try
        {
            await scale.TareAsync();
        }
        catch (AcaiaException error) when (error.Kind == AcaiaErrorKind.NotConnected)
        {
            // A write already queued, such as a heartbeat, stalled and ended the connection first.
        }
        var state = await Async.FirstAsync(scale.ConnectionStates(), state => state != ConnectionState.Connected);
        Assert.Equal(ConnectionState.Disconnected(DisconnectReason.ConnectionLost), state);
        // The last state arrives before the link has finished closing.
        Assert.True(await Async.Eventually(() => link.IsClosed));
    }

    [Fact]
    public void WritesMayTakeTwoSecondsByDefault() =>
        Assert.Equal(2_000, SessionTiming.Standard.WriteTimeout);
}
