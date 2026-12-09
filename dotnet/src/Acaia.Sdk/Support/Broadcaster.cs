using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Acaia.Sdk.Support;

/// <summary>Delivers a sequence of values to any number of subscribers.</summary>
/// <remarks>
/// Each enumeration of <see cref="Stream"/> is one subscription. It first receives the most recent
/// values: one by default, or as many as the broadcaster was created to replay. A subscriber that
/// reads slowly keeps only the newest <see cref="BufferSize"/> values. After <see cref="Finish"/>,
/// every enumeration ends once it has received what it was sent, and a later enumeration receives
/// the recent values and then ends. The broadcaster can be used from any thread.
/// </remarks>
/// <typeparam name="T">The type of the values.</typeparam>
internal sealed class Broadcaster<T>
{
    /// <summary>The number of unread values a subscriber keeps.</summary>
    public const int BufferSize = 64;

    private readonly Lock gate = new();
    private readonly HashSet<Channel<T>> subscribers = [];
    private readonly Queue<T> recent = new();
    private readonly int replayCount;
    private bool isFinished;

    /// <summary>Creates a broadcaster.</summary>
    /// <param name="replayCount">The number of recent values a new subscriber receives first.</param>
    public Broadcaster(int replayCount = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(replayCount);
        this.replayCount = replayCount;
    }

    /// <summary>The number of open subscriptions.</summary>
    public int SubscriberCount
    {
        get
        {
            lock (gate)
            {
                return subscribers.Count;
            }
        }
    }

    /// <summary>
    /// Returns a sequence that, for each enumeration, yields the recent values, then every later one,
    /// and ends when the broadcaster finishes. The subscription opens when the enumeration starts.
    /// </summary>
    /// <param name="cancellationToken">Ends the enumeration with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>The values.</returns>
    public async IAsyncEnumerable<T> Stream([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Subscribe();
        try
        {
            await foreach (var value in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return value;
            }
        }
        finally
        {
            Unsubscribe(channel);
        }
    }

    /// <summary>Delivers a value to every subscriber. Ignored after <see cref="Finish"/>.</summary>
    /// <param name="value">The value.</param>
    public void Send(T value)
    {
        lock (gate)
        {
            if (isFinished)
            {
                return;
            }
            recent.Enqueue(value);
            while (recent.Count > replayCount)
            {
                recent.Dequeue();
            }
            // The channels drop their oldest value when full, so writing never fails or waits.
            foreach (var subscriber in subscribers)
            {
                subscriber.Writer.TryWrite(value);
            }
        }
    }

    /// <summary>Ends every subscription. Later subscribers receive the recent values and then the end.</summary>
    public void Finish()
    {
        List<Channel<T>> open;
        lock (gate)
        {
            isFinished = true;
            open = [.. subscribers];
            subscribers.Clear();
        }
        open.ForEach(channel => channel.Writer.TryComplete());
    }

    /// <summary>Opens a subscription that already holds the recent values.</summary>
    private Channel<T> Subscribe()
    {
        var channel = Channel.CreateBounded<T>(new BoundedChannelOptions(BufferSize)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        lock (gate)
        {
            foreach (var value in recent)
            {
                channel.Writer.TryWrite(value);
            }
            if (isFinished)
            {
                channel.Writer.TryComplete();
            }
            else
            {
                subscribers.Add(channel);
            }
        }
        return channel;
    }

    /// <summary>Closes one subscription.</summary>
    private void Unsubscribe(Channel<T> channel)
    {
        lock (gate)
        {
            subscribers.Remove(channel);
        }
        channel.Writer.TryComplete();
    }
}
