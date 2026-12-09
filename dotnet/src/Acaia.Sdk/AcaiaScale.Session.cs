using System.Runtime.ExceptionServices;
using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;
using Microsoft.Extensions.Logging;

namespace Acaia.Sdk;

/// <summary>The lifecycle of the connection and the session, with the gate held.</summary>
public sealed partial class AcaiaScale
{
    /// <summary>
    /// The shortest time between two timer commands, in milliseconds. A scale can miss a timer
    /// command that directly follows another one. See section 5.5 of the Acaia Open Protocol.
    /// </summary>
    internal const long TimerCommandSpacing = 250;

    /// <summary>
    /// When the writer last finished writing a timer command, as a <see cref="SessionClock.Timestamp"/>.
    /// Used by the writer only.
    /// </summary>
    private long? lastTimerCommand;

    /// <summary>Runs the connection sequence and returns when the scale is sending data.</summary>
    /// <param name="cancellationToken">Ends the attempt.</param>
    /// <returns>A task that completes when the scale is connected.</returns>
    /// <exception cref="AcaiaException">
    /// With <see cref="AcaiaErrorKind.ConnectionLost"/> when the scale does not answer, or
    /// <see cref="AcaiaErrorKind.ConnectionFailed"/> when the scale was started before.
    /// </exception>
    /// <exception cref="OperationCanceledException">When the attempt is cancelled.</exception>
    /// <remarks>When it throws, it returns only once the link is closed.</remarks>
    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        var began = false;
        ExceptionDispatchInfo? failure = null;
        try
        {
            if (phase != Phase.Idle)
            {
                throw new AcaiaException(AcaiaErrorKind.ConnectionFailed);
            }
            began = true;
            phase = Phase.Connecting;
            log.LogInformation("starting session with {Name}", Name);
            Apply(core.Start(clock.Now));
            LaunchTasks();
        }
        catch (Exception error) when (began)
        {
            failure = ExceptionDispatchInfo.Capture(error);
        }
        finally
        {
            gate.Release();
        }
        if (failure is not null)
        {
            // The session began but could not start its work: it ends, and the link is closed.
            log.LogError(failure.SourceException, "starting the session with {Name} failed", Name);
            await EndAsync(DisconnectReason.Requested).ConfigureAwait(false);
            failure.Throw();
        }
        try
        {
            await ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            // A cancellation that arrived just after the scale became ready ends the session, so that
            // the caller never receives a scale that is already disconnected.
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception)
        {
            // The attempt failed or was cancelled. Return only once the link is closed. When the
            // session has already ended, this only waits for the link.
            await EndAsync(DisconnectReason.Requested).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Starts the tasks that read from the link, write to it, and keep time. Call with the gate held.</summary>
    private void LaunchTasks()
    {
        var token = lifetime.Token;
        _ = Task.Run(() => ReadAsync(token), CancellationToken.None);
        _ = Task.Run(() => WriteAsync(token), CancellationToken.None);
        LaunchTimekeeper();
    }

    /// <summary>Passes every notification to the session until the link closes.</summary>
    private async Task ReadAsync(CancellationToken token)
    {
        try
        {
            await foreach (var bytes in link.Incoming.ReadAllAsync(token).ConfigureAwait(false))
            {
                await ReceiveAsync(bytes, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return; // The session ended.
        }
        catch (Exception error)
        {
            log.LogError(error, "reading from {Name} failed", Name);
        }
        await EndAsync(DisconnectReason.ConnectionLost).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the queued commands in order until the session ends or a write fails. A write that
    /// takes longer than the write timeout fails with a <see cref="TimeoutException"/>.
    /// </summary>
    private async Task WriteAsync(CancellationToken token)
    {
        try
        {
            await foreach (var command in outbox.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                var bytes = command.Frame.Bytes;
                await PaceTimerCommandAsync(command, token).ConfigureAwait(false);
                try
                {
                    await link.WriteAsync(bytes, token).WaitAsync(writeTimeout, clock.Provider, token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    log.LogError(error, "writing {Command} to {Name} failed", command, Name);
                    await EndAsync(DisconnectReason.ConnectionLost).ConfigureAwait(false);
                    return;
                }
                RecordTimerCommand(command);
                PublishPacket(PacketDirection.Sent, bytes);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The session ended. Commands that were still queued are not written.
        }
    }

    /// <summary>Starts the task that keeps time, replacing the one that is running. Call with the gate held.</summary>
    private void LaunchTimekeeper()
    {
        timekeeper?.Cancel();
        var source = new CancellationTokenSource();
        timekeeper = source;
        var token = source.Token;
        _ = Task.Run(() => KeepTimeAsync(token), CancellationToken.None);
    }

    /// <summary>Waits for each deadline of the session and lets it do its work.</summary>
    private async Task KeepTimeAsync(CancellationToken token)
    {
        try
        {
            while (await NextDeadlineAsync(token).ConfigureAwait(false) is { } deadline)
            {
                await clock.SleepUntilAsync(deadline, token).ConfigureAwait(false);
                await AdvanceAsync(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The session ended, or a newer timekeeper took over.
        }
        catch (Exception error)
        {
            // Without the timekeeper, the heartbeat and the liveness check would stop unnoticed.
            log.LogError(error, "keeping time for {Name} failed", Name);
            await EndAsync(DisconnectReason.ConnectionLost).ConfigureAwait(false);
        }
    }

    /// <summary>The next deadline of the session, or <see langword="null"/> when it is over.</summary>
    private async Task<long?> NextDeadlineAsync(CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return core.NextDeadline;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Ends the connection and tells every subscriber. Returns when the link is closed, also for a
    /// caller that arrives while another one is closing it.
    /// </summary>
    private async Task EndAsync(DisconnectReason reason)
    {
        Task? closing;
        await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (phase != Phase.Disconnected)
            {
                TearDown(reason);
            }
            closing = closeTask;
        }
        finally
        {
            gate.Release();
        }
        if (closing is not null)
        {
            await closing.ConfigureAwait(false);
        }
    }

    /// <summary>Stops the session, tells every subscriber, and starts closing the link. Call with the gate held.</summary>
    private void TearDown(DisconnectReason reason)
    {
        phase = Phase.Disconnected;
        log.LogInformation("session with {Name} ended: {Reason}", Name, reason);
        core.Close();
        lifetime.Cancel();
        timekeeper?.Cancel();
        timekeeper = null;
        outbox.Writer.TryComplete();
        // The last state arrives before the sequences end.
        states.Send(ConnectionState.Disconnected(reason));
        weights.Finish();
        timers.Finish();
        batteries.Finish();
        statuses.Finish();
        states.Finish();
        packets.Finish();
        if (reason == DisconnectReason.Requested)
        {
            ready.TrySetCanceled();
        }
        else
        {
            ready.TrySetException(new AcaiaException(AcaiaErrorKind.ConnectionLost));
        }
        closeTask = Task.Run(CloseLinkAsync, CancellationToken.None);
    }

    /// <summary>Closes the link, and logs a failure to close it.</summary>
    private async Task CloseLinkAsync()
    {
        try
        {
            await link.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            log.LogError(error, "closing the link to {Name} failed", Name);
        }
    }

    /// <summary>Queues a command from the application. The command is built only when the scale is connected.</summary>
    private async Task SendAsync(Func<Command?> build, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (phase != Phase.Connected)
            {
                throw new AcaiaException(AcaiaErrorKind.NotConnected);
            }
            if (build() is not { } command)
            {
                return;
            }
            log.LogInformation("sending {Command} to {Name}", command, Name);
            outbox.Writer.TryWrite(command);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Queues a timer command, unless the scale has no timer.</summary>
    private Task SendTimerAsync(TimerAction action, CancellationToken cancellationToken) =>
        SendAsync(
            () =>
            {
                if (HasTimer)
                {
                    return core.TimerCommand(action);
                }
                log.LogInformation("{Name} has no timer, so the timer command {Action} is not sent", Name, action);
                return null;
            },
            cancellationToken);

    /// <summary>
    /// Waits until a timer command can be written, at least <see cref="TimerCommandSpacing"/> after
    /// the previous one. Other commands do not wait.
    /// </summary>
    private async Task PaceTimerCommandAsync(Command command, CancellationToken token)
    {
        if (command.Kind != CommandKind.Timer)
        {
            return;
        }
        if (lastTimerCommand is { } last)
        {
            await clock.SleepUntilElapsedAsync(last, TimeSpan.FromMilliseconds(TimerCommandSpacing), token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Notes when a timer command was written. The spacing counts from the end of the write, so
    /// that a write delayed after its wait cannot bring the next command closer.
    /// </summary>
    private void RecordTimerCommand(Command command)
    {
        if (command.Kind == CommandKind.Timer)
        {
            lastTimerCommand = clock.Timestamp;
        }
    }

    /// <summary>Passes received bytes to the session.</summary>
    private async Task ReceiveAsync(byte[] bytes, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            PublishPacket(PacketDirection.Received, bytes);
            var deadline = core.NextDeadline;
            var effects = core.Receive(bytes, clock.Now);
            // A received frame only moves the deadlines later today. Should one ever bring the next
            // deadline forward, the timekeeper, asleep until the old one, starts again.
            if (deadline is { } previous && core.NextDeadline is { } next && next < previous)
            {
                LaunchTimekeeper();
            }
            Apply(effects);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Lets the session do the work that is due now.</summary>
    private async Task AdvanceAsync(CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Apply(core.Advance(clock.Now));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Carries out what the session asks for. Call with the gate held.</summary>
    private void Apply(IReadOnlyList<SessionEffect> effects)
    {
        foreach (var effect in effects)
        {
            switch (effect)
            {
                case SessionEffect.Send send:
                    // The outbox has no limit, so queuing never fails while it is open.
                    outbox.Writer.TryWrite(send.Command);
                    break;
                case SessionEffect.Report report:
                    Handle(report.Event);
                    break;
            }
        }
    }

    /// <summary>Publishes one event of the session. Call with the gate held.</summary>
    private void Handle(SessionEvent sessionEvent)
    {
        switch (sessionEvent)
        {
            case SessionEvent.Ready:
                BecomeConnected();
                break;
            case SessionEvent.WeightReported weight:
                weights.Send(Weight.From(weight.Reading));
                break;
            case SessionEvent.TimerReported timer:
                timers.Send(ScaleTimer.From(timer.Reading));
                break;
            case SessionEvent.BatteryReported battery:
                PublishBattery(battery.Percent);
                break;
            case SessionEvent.StatusReported status:
                statuses.Send(ScaleStatus.From(status.Reading));
                break;
            case SessionEvent.FrameRejected rejected:
                log.LogError("rejected a frame from {Name}: {Failure}", Name, rejected.Failure);
                break;
            case SessionEvent.Lost:
                log.LogError("{Name} stopped sending data", Name);
                TearDown(DisconnectReason.ConnectionLost);
                break;
        }
    }

    /// <summary>Marks the connection sequence as complete.</summary>
    private void BecomeConnected()
    {
        if (phase != Phase.Connecting)
        {
            return;
        }
        phase = Phase.Connected;
        log.LogInformation("{Name} is connected", Name);
        states.Send(ConnectionState.Connected);
        ready.TrySetResult();
    }

    /// <summary>Publishes the battery level when it changed. A level above 100 % is reported as 100 %.</summary>
    private void PublishBattery(byte percent)
    {
        var level = Math.Min((int)percent, ScaleStatus.FullBattery);
        if (level == lastBattery)
        {
            return;
        }
        lastBattery = level;
        batteries.Send(level);
    }

    /// <summary>Delivers one raw packet with the current time.</summary>
    private void PublishPacket(PacketDirection direction, byte[] bytes)
    {
        lock (packetLock)
        {
            packets.Send(new RawPacket(direction, bytes, clock.UtcNow));
        }
    }
}
