using System.Runtime.CompilerServices;
using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;
using Acaia.Sdk.Simulator;
using Acaia.Sdk.Support;
using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Acaia.Sdk;

/// <summary>Finds Acaia scales and connects to them.</summary>
/// <remarks>
/// <code>
/// var central = new AcaiaCentral();
/// DiscoveredScale? found = null;
/// await foreach (var discovered in central.ScanAsync(cancellationToken))
/// {
///     found = discovered;
///     break; // Ends the scan before connecting.
/// }
/// var scale = await central.ConnectAsync(found!);
/// </code>
/// Create one instance and keep it for as long as the application uses scales. On Windows, with the
/// Windows target, and on Linux, through BlueZ, <c>new AcaiaCentral()</c> reaches scales over
/// Bluetooth Low Energy. On every platform, <see cref="Simulated"/> offers a simulated scale.
/// </remarks>
public sealed partial class AcaiaCentral
{
    private readonly IScaleTransport transport;
    private readonly SessionTiming timing;
    private readonly TimeProvider timeProvider;
    private readonly ILoggerFactory loggerFactory;
    private readonly ILogger log;

    /// <summary>Creates a central on a given transport.</summary>
    internal AcaiaCentral(IScaleTransport transport, SessionTiming timing, TimeProvider timeProvider, ILoggerFactory loggerFactory)
    {
        this.transport = transport;
        this.timing = timing;
        this.timeProvider = timeProvider;
        this.loggerFactory = loggerFactory;
        log = loggerFactory.CreateLogger(LogCategories.Central);
    }

    /// <summary>
    /// Creates a central that offers one simulated Onyx and needs no hardware.
    /// </summary>
    /// <remarks>
    /// Use it on any operating system, in design-time previews, and in tests. The simulated scale
    /// carries a load that rises and holds in a repeating cycle, and it answers the tare, timer, and
    /// status request commands.
    /// </remarks>
    /// <param name="loggerFactory">Receives the SDK's log messages. By default they are dropped.</param>
    /// <returns>The central.</returns>
    public static AcaiaCentral Simulated(ILoggerFactory? loggerFactory = null)
    {
        var factory = loggerFactory ?? NullLoggerFactory.Instance;
        return new AcaiaCentral(new SimulatedTransport(TimeProvider.System, factory), SessionTiming.Standard, TimeProvider.System, factory);
    }

    /// <summary>Scans for supported scales.</summary>
    /// <remarks>
    /// Each enumeration runs its own scan, until the consumer stops enumerating or the token is
    /// cancelled. A scale can be reported more than once.
    /// </remarks>
    /// <param name="cancellationToken">Ends the scan with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>
    /// The scales found. The enumeration fails with an <see cref="AcaiaException"/> of kind
    /// <see cref="AcaiaErrorKind.BluetoothUnavailable"/> when Bluetooth cannot be used.
    /// </returns>
    public async IAsyncEnumerable<DiscoveredScale> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        log.LogInformation("scan started");
        var discoveries = transport.ScanAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        await using (discoveries.ConfigureAwait(false))
        {
            while (await NextAsync(discoveries).ConfigureAwait(false))
            {
                var discovery = discoveries.Current;
                if (ScaleModels.FromAdvertisedName(discovery.Name) is { } model)
                {
                    yield return new DiscoveredScale(discovery.Id, discovery.Name, discovery.Rssi, model);
                }
            }
        }
    }

    /// <summary>Connects to a scale and waits until it sends data.</summary>
    /// <remarks>
    /// End the scan first: Windows connects less reliably while it scans. When the first attempt
    /// fails, as it often does on Windows, a second one is made before this method fails.
    /// </remarks>
    /// <param name="scale">A scale that <see cref="ScanAsync"/> reported.</param>
    /// <param name="intervals">
    /// How often the scale reports the weight, the timer, and the battery level, or
    /// <see langword="null"/> for <see cref="EventIntervals.Standard"/>.
    /// <see cref="AcaiaScale.SetEventIntervalsAsync"/> changes them later.
    /// </param>
    /// <param name="cancellationToken">Ends the attempt with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>The connected scale.</returns>
    /// <exception cref="AcaiaException">When the connection cannot be established.</exception>
    /// <exception cref="OperationCanceledException">When the attempt is cancelled.</exception>
    public async Task<AcaiaScale> ConnectAsync(
        DiscoveredScale scale,
        EventIntervals? intervals = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scale);
        log.LogInformation("connecting to {Name}", scale.Name);
        try
        {
            var link = await transport.ConnectAsync(scale.Id, cancellationToken).ConfigureAwait(false);
            AcaiaScale connected;
            try
            {
                connected = new AcaiaScale(scale, link, timing, timeProvider, intervals ?? EventIntervals.Standard, loggerFactory);
            }
            catch (Exception)
            {
                // No scale owns the link yet, so it is closed here.
                await link.CloseAsync().ConfigureAwait(false);
                throw;
            }
            // From here on, the scale closes the link when it fails to start.
            await connected.StartAsync(cancellationToken).ConfigureAwait(false);
            return connected;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.LogInformation("connecting to {Name} was cancelled", scale.Name);
            throw;
        }
        catch (Exception error)
        {
            log.LogError(error, "connecting to {Name} failed", scale.Name);
            throw;
        }
    }

    /// <summary>Moves to the next discovery, and logs a scan that fails.</summary>
    private async Task<bool> NextAsync(IAsyncEnumerator<TransportDiscovery> discoveries)
    {
        try
        {
            return await discoveries.MoveNextAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            log.LogError(error, "scan failed");
            throw;
        }
    }
}
