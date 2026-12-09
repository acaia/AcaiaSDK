using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using Acaia.Sdk.Session;
using Acaia.Sdk.Support;
using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging;

namespace Acaia.Sdk.Simulator;

/// <summary>A transport that offers one simulated Onyx and needs no hardware.</summary>
internal sealed class SimulatedTransport : IScaleTransport
{
    /// <summary>The name the simulated scale advertises.</summary>
    public const string ScaleName = "ACAIAM-O SIMULATED";

    /// <summary>The signal strength the simulated scale reports, in dBm.</summary>
    public const int Rssi = -50;

    /// <summary>The largest Bluetooth address, which has 48 bits.</summary>
    private const ulong MaxAddress = (1UL << 48) - 1;

    private readonly TimeProvider timeProvider;
    private readonly ILogger log;

    /// <summary>Creates the transport.</summary>
    /// <param name="timeProvider">The clock the simulated scale runs on.</param>
    /// <param name="loggerFactory">Creates the logger of the simulated links.</param>
    public SimulatedTransport(TimeProvider timeProvider, ILoggerFactory loggerFactory)
    {
        this.timeProvider = timeProvider;
        log = loggerFactory.CreateLogger(LogCategories.Simulator);
        Discovery = new TransportDiscovery(RandomAddress(), ScaleName, Rssi);
    }

    /// <summary>The one device a scan reports.</summary>
    public TransportDiscovery Discovery { get; }

    /// <summary>Reports the simulated scale. Like a real scan, the enumeration stays open until the consumer stops.</summary>
    /// <param name="cancellationToken">Ends the scan.</param>
    /// <returns>The discovery.</returns>
    public async IAsyncEnumerable<TransportDiscovery> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return Discovery;
        await Task.Delay(Timeout.InfiniteTimeSpan, timeProvider, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens a link to the simulated scale.</summary>
    /// <param name="id">The identifier from the discovery.</param>
    /// <param name="cancellationToken">Ends the attempt.</param>
    /// <returns>The open link.</returns>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.ScaleNotFound"/> for another identifier.</exception>
    public Task<IScaleLink> ConnectAsync(ulong id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (id != Discovery.Id)
        {
            throw new AcaiaException(AcaiaErrorKind.ScaleNotFound);
        }
        var link = new SimulatedLink(new SessionClock(timeProvider), SimulatedPour.Load, log);
        link.Start();
        return Task.FromResult<IScaleLink>(link);
    }

    /// <summary>A random 48-bit address, so that two simulated centrals offer different scales.</summary>
    private static ulong RandomAddress() => BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(sizeof(ulong))) & MaxAddress;
}

/// <summary>A link to a simulated scale that runs in real time, or in the virtual time of a fake time provider.</summary>
internal sealed class SimulatedLink : IScaleLink
{
    /// <summary>How often the link asks the simulated scale for notifications, in milliseconds.</summary>
    private const long StepInterval = 20;

    private readonly SessionClock clock;
    private readonly Func<long, int> load;
    private readonly ILogger log;
    private readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SimulatedScaleCore scale = new();
    private readonly Lock gate = new();
    private long openedAt;

    /// <summary>Stops the task that produces notifications. <see langword="null"/> when the link is not open.</summary>
    private CancellationTokenSource? runner;

    /// <summary>Creates a closed link. Call <see cref="Start"/> to open it.</summary>
    /// <param name="clock">The clock the simulated scale runs on.</param>
    /// <param name="load">The load in tenths of a gram, as a function of the time since the link opened.</param>
    /// <param name="log">The logger.</param>
    public SimulatedLink(SessionClock clock, Func<long, int> load, ILogger log)
    {
        this.clock = clock;
        this.load = load;
        this.log = log;
    }

    /// <inheritdoc/>
    public ChannelReader<byte[]> Incoming => incoming.Reader;

    /// <summary>Opens the link.</summary>
    public void Start()
    {
        CancellationToken token;
        lock (gate)
        {
            if (runner is not null)
            {
                return;
            }
            openedAt = clock.Now;
            runner = new CancellationTokenSource();
            token = runner.Token;
        }
        log.LogInformation("simulated scale started");
        _ = Task.Run(() => RunAsync(token), CancellationToken.None);
    }

    /// <inheritdoc/>
    public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (runner is null)
            {
                throw new AcaiaException(AcaiaErrorKind.NotConnected);
            }
            scale.Receive(bytes, clock.Now);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task CloseAsync()
    {
        lock (gate)
        {
            runner?.Cancel();
            runner = null;
            incoming.Writer.TryComplete();
        }
        return Task.CompletedTask;
    }

    /// <summary>Moves the simulated scale forward in steps until the link closes.</summary>
    private async Task RunAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                await clock.SleepUntilAsync(clock.Now + StepInterval, token).ConfigureAwait(false);
                Step(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            log.LogInformation("simulated scale stopped");
        }
    }

    /// <summary>Moves the simulated scale to the current time and delivers its notifications.</summary>
    private void Step(CancellationToken token)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var now = clock.Now;
            scale.SetLoad(load(now - openedAt));
            foreach (var notification in scale.Advance(now))
            {
                incoming.Writer.TryWrite(notification);
            }
        }
    }
}
