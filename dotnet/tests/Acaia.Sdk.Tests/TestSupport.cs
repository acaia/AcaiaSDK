using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Acaia.Sdk.Transport;

namespace Acaia.Sdk.Tests;

/// <summary>A link that a test controls: it records writes and delivers the bytes the test pushes.</summary>
internal sealed class FakeLink : IScaleLink
{
    private readonly Channel<byte[]> channel = Channel.CreateUnbounded<byte[]>();
    private readonly Lock gate = new();
    private readonly List<byte[]> recordedWrites = [];
    private bool closed;
    private bool failing;
    private bool stalling;

    /// <inheritdoc/>
    public ChannelReader<byte[]> Incoming => channel.Reader;

    /// <summary>The writes received so far, in order.</summary>
    public IReadOnlyList<byte[]> Writes
    {
        get
        {
            lock (gate)
            {
                return [.. recordedWrites];
            }
        }
    }

    /// <summary>Whether the SDK closed the link.</summary>
    public bool IsClosed
    {
        get
        {
            lock (gate)
            {
                return closed;
            }
        }
    }

    /// <summary>Whether a write with these bytes was received.</summary>
    public bool Wrote(byte[] bytes) => Writes.Any(write => write.SequenceEqual(bytes));

    /// <summary>The number of writes with these bytes.</summary>
    public int WriteCount(byte[] bytes) => Writes.Count(write => write.SequenceEqual(bytes));

    /// <summary>Makes every later write fail.</summary>
    public void FailWrites()
    {
        lock (gate)
        {
            failing = true;
        }
    }

    /// <summary>Makes every later write never finish, even when it is cancelled.</summary>
    public void StallWrites()
    {
        lock (gate)
        {
            stalling = true;
        }
    }

    /// <summary>Delivers bytes as one notification from the scale.</summary>
    public void Push(byte[] bytes) => channel.Writer.TryWrite(bytes);

    /// <summary>Ends the link from the scale's side.</summary>
    public void Drop() => channel.Writer.TryComplete();

    /// <inheritdoc/>
    public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (failing)
            {
                throw new AcaiaException(AcaiaErrorKind.NotConnected);
            }
            if (stalling)
            {
                return new TaskCompletionSource().Task;
            }
            recordedWrites.Add(bytes);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task CloseAsync()
    {
        lock (gate)
        {
            closed = true;
        }
        channel.Writer.TryComplete();
        return Task.CompletedTask;
    }
}

/// <summary>A transport that a test controls: it reports fixed discoveries and hands out one link.</summary>
internal sealed class FakeTransport(
    IReadOnlyList<TransportDiscovery> discoveries,
    FakeLink link,
    AcaiaException? scanError = null,
    bool staysOpen = false) : IScaleTransport
{
    private int endedScans;

    /// <summary>The number of scans that have ended, for any reason.</summary>
    public int EndedScanCount => Volatile.Read(ref endedScans);

    /// <inheritdoc/>
    public async IAsyncEnumerable<TransportDiscovery> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            foreach (var discovery in discoveries)
            {
                yield return discovery;
            }
            if (staysOpen)
            {
                await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
            }
            if (scanError is not null)
            {
                throw scanError;
            }
        }
        finally
        {
            Interlocked.Increment(ref endedScans);
        }
    }

    /// <inheritdoc/>
    public Task<IScaleLink> ConnectAsync(ulong id, CancellationToken cancellationToken)
    {
        if (discoveries.All(discovery => discovery.Id != id))
        {
            throw new AcaiaException(AcaiaErrorKind.ScaleNotFound);
        }
        return Task.FromResult<IScaleLink>(link);
    }
}
