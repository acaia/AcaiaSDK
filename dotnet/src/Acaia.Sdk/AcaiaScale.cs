using System.Threading.Channels;
using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;
using Acaia.Sdk.Support;
using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging;

namespace Acaia.Sdk;

/// <summary>A connected Acaia scale.</summary>
/// <remarks>
/// <para>
/// Get one from <see cref="AcaiaCentral.ConnectAsync"/>. Read the weight, the timer, the battery
/// level, and the status from the update sequences, and send the tare and timer commands with the
/// methods.
/// </para>
/// <code>
/// await using var scale = await central.ConnectAsync(discovered);
/// await foreach (var weight in scale.WeightUpdates())
/// {
///     Console.WriteLine($"{weight.Value} {weight.IsStable}");
/// }
/// </code>
/// <para>
/// Each enumeration of an update sequence first yields the latest value, then each later one, and
/// ends when the connection ends. An enumeration that starts after the connection ended yields the
/// last value and then ends.
/// </para>
/// <para>
/// A scale does not reconnect: after <see cref="ConnectionState.Disconnected"/>, connect again. Call
/// <see cref="DisconnectAsync"/>, or dispose the scale, when the application no longer needs it; the
/// connection stays open until then, or until the link drops.
/// </para>
/// <para>The methods can be called from any thread. The scale runs its work one operation at a time.</para>
/// </remarks>
public sealed partial class AcaiaScale : IAsyncDisposable
{
    /// <summary>The stage of the connection.</summary>
    private enum Phase
    {
        /// <summary>Created, and <see cref="StartAsync"/> has not been called.</summary>
        Idle,

        /// <summary>The connection sequence is running.</summary>
        Connecting,

        /// <summary>The scale is sending data.</summary>
        Connected,

        /// <summary>The connection ended.</summary>
        Disconnected,
    }

    private readonly IScaleLink link;
    private readonly SessionClock clock;

    /// <summary>The longest time one write may take.</summary>
    private readonly TimeSpan writeTimeout;
    private readonly ILogger log;

    /// <summary>
    /// Lets one operation at a time use the mutable state below, like an actor. Every field that is
    /// not read-only is used with the gate held, except <see cref="phase"/>, which is also read without it.
    /// </summary>
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>The commands waiting to be written, in order. The writer task is its only reader.</summary>
    private readonly Channel<Command> outbox = Channel.CreateUnbounded<Command>(new UnboundedChannelOptions { SingleReader = true });

    private readonly Broadcaster<Weight> weights = new();
    private readonly Broadcaster<ScaleTimer> timers = new();
    private readonly Broadcaster<int> batteries = new();
    private readonly Broadcaster<ScaleStatus> statuses = new();
    private readonly Broadcaster<ConnectionState> states = new();

    /// <summary>
    /// Delivers the raw packets, and replays the recent ones so that a new subscriber also sees the
    /// connection sequence.
    /// </summary>
    private readonly Broadcaster<RawPacket> packets = new(Broadcaster<RawPacket>.BufferSize);

    /// <summary>
    /// Makes taking a packet's timestamp and delivering the packet one step, so that the writer and
    /// the reader deliver packets in timestamp order.
    /// </summary>
    private readonly Lock packetLock = new();

    /// <summary>The protocol logic of the connection.</summary>
    private readonly SessionCore core;

    /// <summary>Stops the reader and the writer when the connection ends.</summary>
    private readonly CancellationTokenSource lifetime = new();

    /// <summary>Completes when the connection sequence completes, or fails when it fails.</summary>
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private volatile Phase phase = Phase.Idle;

    /// <summary>Stops the running timekeeper.</summary>
    private CancellationTokenSource? timekeeper;

    /// <summary>Closes the link. Set when the connection ends, so that every caller can wait for it.</summary>
    private Task? closeTask;

    /// <summary>The battery level delivered most recently.</summary>
    private int? lastBattery;

    /// <summary>Creates a scale for an open link. Call <see cref="StartAsync"/> before use.</summary>
    internal AcaiaScale(
        DiscoveredScale scale,
        IScaleLink link,
        SessionTiming timing,
        TimeProvider timeProvider,
        EventIntervals intervals,
        ILoggerFactory loggerFactory)
    {
        HasTimer = scale.HasTimer;
        Id = scale.Id;
        Name = scale.Name;
        writeTimeout = TimeSpan.FromMilliseconds(timing.WriteTimeout);
        this.link = link;
        clock = new SessionClock(timeProvider);
        log = loggerFactory.CreateLogger(LogCategories.Session);
        core = new SessionCore(scale.Model, scale.NeedsHeartbeat, timing, intervals);
    }

    /// <summary>The identifier of the scale, equal to <see cref="DiscoveredScale.Id"/>.</summary>
    public ulong Id { get; }

    /// <summary>The Bluetooth name of the scale.</summary>
    public string Name { get; }

    /// <summary>
    /// Whether the scale has a timer, equal to <see cref="DiscoveredScale.HasTimer"/>. On a scale
    /// without one, the timer methods do nothing.
    /// </summary>
    public bool HasTimer { get; }

    /// <summary>Whether the scale is connected.</summary>
    public bool IsConnected => phase == Phase.Connected;

    // Reading

    /// <summary>The weight, each time the scale reports it. Onyx reports about ten times per second.</summary>
    /// <param name="cancellationToken">Ends the enumeration with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>The readings, starting with the latest one.</returns>
    public IAsyncEnumerable<Weight> WeightUpdates(CancellationToken cancellationToken = default) =>
        weights.Stream(cancellationToken);

    /// <summary>
    /// The timer, each time the scale reports it. See <see cref="ScaleTimer.State"/> for the models
    /// that report the timer state.
    /// </summary>
    /// <param name="cancellationToken">Ends the enumeration with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>The readings, starting with the latest one.</returns>
    public IAsyncEnumerable<ScaleTimer> TimerUpdates(CancellationToken cancellationToken = default) =>
        timers.Stream(cancellationToken);

    /// <summary>The battery level in percent, 0 to 100, each time it changes.</summary>
    /// <param name="cancellationToken">Ends the enumeration with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>The levels, starting with the latest one.</returns>
    public IAsyncEnumerable<int> BatteryUpdates(CancellationToken cancellationToken = default) =>
        batteries.Stream(cancellationToken);

    /// <summary>
    /// The status, each time the scale reports it. Onyx reports it about once per second. To get the
    /// status from a scale that reports it less often, call <see cref="RequestStatusAsync"/>.
    /// </summary>
    /// <param name="cancellationToken">Ends the enumeration with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>The statuses, starting with the latest one.</returns>
    public IAsyncEnumerable<ScaleStatus> StatusUpdates(CancellationToken cancellationToken = default) =>
        statuses.Stream(cancellationToken);

    /// <summary>
    /// The connection state, each time it changes. The last state, <see cref="ConnectionState.Disconnected"/>,
    /// arrives before the update sequences end.
    /// </summary>
    /// <param name="cancellationToken">Ends the enumeration with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>The states, starting with the latest one.</returns>
    public IAsyncEnumerable<ConnectionState> ConnectionStates(CancellationToken cancellationToken = default) =>
        states.Stream(cancellationToken);

    /// <summary>
    /// The raw bytes of every write to the scale and every notification from it, for diagnostics and
    /// for learning the protocol. Each enumeration starts with the most recent packets, which right
    /// after connecting include the connection sequence. The SDK has no way to send bytes of your
    /// own: packets are for reading only.
    /// </summary>
    /// <param name="cancellationToken">Ends the enumeration with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>The packets, starting with up to 64 recent ones.</returns>
    public IAsyncEnumerable<RawPacket> RawPackets(CancellationToken cancellationToken = default) =>
        packets.Stream(cancellationToken);

    // Commands

    /// <summary>Sets the current weight as zero. The scale does not confirm the command. The weight updates show the result.</summary>
    /// <param name="cancellationToken">Ends the wait for the scale's other operations.</param>
    /// <returns>A task that completes when the command is queued.</returns>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.NotConnected"/> when the scale is not connected.</exception>
    public Task TareAsync(CancellationToken cancellationToken = default) =>
        SendAsync(() => Command.Tare, cancellationToken);

    /// <summary>Starts the timer.</summary>
    /// <remarks>
    /// On Onyx and Pyxis2, the timer starts only from the ready state. To restart a stopped timer,
    /// call <see cref="ResetTimerAsync"/> first, and then this method.
    /// <para>
    /// The scale can miss a timer command that directly follows another one, so the SDK writes each
    /// timer command at least 250 ms after the previous one. On a scale without a timer, such as
    /// Umbra (see <see cref="HasTimer"/>), the timer methods do nothing.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Ends the wait for the scale's other operations.</param>
    /// <returns>A task that completes when the command is queued.</returns>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.NotConnected"/> when the scale is not connected.</exception>
    public Task StartTimerAsync(CancellationToken cancellationToken = default) =>
        SendTimerAsync(TimerAction.Start, cancellationToken);

    /// <summary>Stops the timer. The timer keeps its value.</summary>
    /// <param name="cancellationToken">Ends the wait for the scale's other operations.</param>
    /// <returns>A task that completes when the command is queued.</returns>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.NotConnected"/> when the scale is not connected.</exception>
    public Task StopTimerAsync(CancellationToken cancellationToken = default) =>
        SendTimerAsync(TimerAction.Stop, cancellationToken);

    /// <summary>Returns the timer to zero and to the ready state.</summary>
    /// <param name="cancellationToken">Ends the wait for the scale's other operations.</param>
    /// <returns>A task that completes when the command is queued.</returns>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.NotConnected"/> when the scale is not connected.</exception>
    public Task ResetTimerAsync(CancellationToken cancellationToken = default) =>
        SendTimerAsync(TimerAction.Reset, cancellationToken);

    /// <summary>Sets how often the scale reports the weight, the timer, and the battery level.</summary>
    /// <remarks>
    /// A new connection starts with the intervals given to <see cref="AcaiaCentral.ConnectAsync"/>.
    /// Use this method to change them later. The scale does not confirm the command. The rates of
    /// <see cref="WeightUpdates"/>, <see cref="TimerUpdates"/>, and <see cref="BatteryUpdates"/> show the result.
    /// </remarks>
    /// <param name="intervals">The intervals to ask for.</param>
    /// <param name="cancellationToken">Ends the wait for the scale's other operations.</param>
    /// <returns>A task that completes when the command is queued.</returns>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.NotConnected"/> when the scale is not connected.</exception>
    public Task SetEventIntervalsAsync(EventIntervals intervals, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intervals);
        return SendAsync(() => Command.FromIntervals(intervals), cancellationToken);
    }

    /// <summary>
    /// Asks the scale for its status. The scale answers with a status message, which
    /// <see cref="StatusUpdates"/> and <see cref="BatteryUpdates"/> deliver.
    /// </summary>
    /// <param name="cancellationToken">Ends the wait for the scale's other operations.</param>
    /// <returns>A task that completes when the command is queued.</returns>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.NotConnected"/> when the scale is not connected.</exception>
    public Task RequestStatusAsync(CancellationToken cancellationToken = default) =>
        SendAsync(() => Command.StatusRequest, cancellationToken);

    /// <summary>
    /// Ends the connection, and returns when the link is closed. Disconnecting a disconnected scale
    /// does nothing.
    /// </summary>
    /// <returns>A task that completes when the link is closed.</returns>
    public Task DisconnectAsync() => EndAsync(DisconnectReason.Requested);

    /// <summary>Disconnects the scale. See <see cref="DisconnectAsync"/>.</summary>
    /// <returns>A task that completes when the link is closed.</returns>
    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);
}
