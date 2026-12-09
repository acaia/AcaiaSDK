namespace Acaia.Sdk.Session;

/// <summary>The time constants of a session, in milliseconds. See section 4 of the Acaia Open Protocol.</summary>
/// <param name="HeartbeatInterval">The time between two heartbeat commands.</param>
/// <param name="NotificationRequestDelay">The time between the identify command and the notification request command.</param>
/// <param name="LivenessTimeout">The time without a valid frame after which the connection counts as lost.</param>
/// <param name="IdentifyRetryInterval">
/// The time after an identify command at which it is sent again, when the scale has sent no message by then.
/// </param>
/// <param name="WriteTimeout">
/// The longest time one write may take. A write that takes longer ends the connection, so that the
/// commands behind it are not held back without notice.
/// </param>
internal sealed record SessionTiming(
    long HeartbeatInterval,
    long NotificationRequestDelay,
    long LivenessTimeout,
    long IdentifyRetryInterval = 1_000,
    long WriteTimeout = 2_000)
{
    /// <summary>The values the protocol specifies.</summary>
    public static SessionTiming Standard { get; } = new(
        HeartbeatInterval: 2_000,
        NotificationRequestDelay: 150,
        LivenessTimeout: 5_000);
}

/// <summary>
/// A source of monotonic time in milliseconds that can also wait, on top of a <see cref="TimeProvider"/>.
/// Tests pass a fake time provider to run in virtual time.
/// </summary>
internal sealed class SessionClock
{
    /// <summary>The timestamp from which <see cref="Now"/> counts.</summary>
    private readonly long origin;

    /// <summary>Creates a clock that starts at zero now.</summary>
    /// <param name="provider">The source of time.</param>
    public SessionClock(TimeProvider provider)
    {
        Provider = provider;
        origin = provider.GetTimestamp();
    }

    /// <summary>The source of time.</summary>
    public TimeProvider Provider { get; }

    /// <summary>The time since the clock was created, in milliseconds. Only differences are meaningful.</summary>
    public long Now => (long)Provider.GetElapsedTime(origin).TotalMilliseconds;

    /// <summary>The current time of the provider at its full resolution, for <see cref="SleepUntilElapsedAsync"/>.</summary>
    public long Timestamp => Provider.GetTimestamp();

    /// <summary>The current wall-clock time, for the timestamps of raw packets.</summary>
    public DateTimeOffset UtcNow => Provider.GetUtcNow();

    /// <summary>Waits until <see cref="Now"/> reaches <paramref name="deadline"/>. Returns at once when it already has.</summary>
    /// <param name="deadline">The time to wait for.</param>
    /// <param name="cancellationToken">Ends the wait early.</param>
    /// <returns>A task that completes at the deadline.</returns>
    /// <exception cref="OperationCanceledException">When the wait is cancelled.</exception>
    public Task SleepUntilAsync(long deadline, CancellationToken cancellationToken)
    {
        var remaining = deadline - Now;
        if (remaining <= 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        return Task.Delay(TimeSpan.FromMilliseconds(remaining), Provider, cancellationToken);
    }

    /// <summary>
    /// Waits until at least <paramref name="duration"/> has passed since a <see cref="Timestamp"/>.
    /// Returns at once when it already has. Unlike <see cref="SleepUntilAsync"/>, which counts in whole
    /// milliseconds, this wait never ends early.
    /// </summary>
    /// <param name="since">The timestamp the duration counts from.</param>
    /// <param name="duration">The time to let pass.</param>
    /// <param name="cancellationToken">Ends the wait early.</param>
    /// <returns>A task that completes when the duration has passed.</returns>
    /// <exception cref="OperationCanceledException">When the wait is cancelled.</exception>
    public async Task SleepUntilElapsedAsync(long since, TimeSpan duration, CancellationToken cancellationToken)
    {
        // A timer can fire slightly early, so the time is read again after each wait.
        for (var remaining = duration - Provider.GetElapsedTime(since);
            remaining > TimeSpan.Zero;
            remaining = duration - Provider.GetElapsedTime(since))
        {
            // A delay counts in whole milliseconds, so the rest is rounded up.
            var wait = TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds));
            await Task.Delay(wait, Provider, cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }
}
