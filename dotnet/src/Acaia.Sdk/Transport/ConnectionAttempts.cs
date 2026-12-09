using Microsoft.Extensions.Logging;

namespace Acaia.Sdk.Transport;

/// <summary>How many times to try to open a link, and how long the tries may take.</summary>
/// <param name="Attempts">The most attempts to make.</param>
/// <param name="AttemptTimeout">
/// The longest time one attempt may take until its connection is made. Once the connection is made,
/// only <paramref name="Timeout"/> limits the attempt.
/// </param>
/// <param name="RetryDelay">How long to wait after a failed attempt before the next one.</param>
/// <param name="Timeout">The longest time all attempts and the waits between them may take.</param>
internal sealed record ConnectionAttemptPolicy(int Attempts, TimeSpan AttemptTimeout, TimeSpan RetryDelay, TimeSpan Timeout)
{
    /// <summary>The longest time the attempts take when none of them makes its connection.</summary>
    public TimeSpan Budget => (AttemptTimeout * Attempts) + (RetryDelay * (Attempts - 1));
}

/// <summary>
/// Runs the attempts to open a link: a failed attempt that may succeed when repeated is followed by
/// another one, until the attempts run out.
/// </summary>
/// <remarks>
/// A first attempt often fails on Windows: service discovery reports the scale as unreachable, or
/// never completes. A second attempt usually succeeds.
/// </remarks>
internal static class ConnectionAttempts
{
    /// <summary>Runs attempts until one succeeds, one fails for good, or the attempts run out.</summary>
    /// <typeparam name="T">What a successful attempt returns.</typeparam>
    /// <param name="attempt">
    /// Makes one attempt. It receives a token that ends the attempt when it takes too long or the
    /// caller is cancelled, and an action to call once the connection is made, which lifts the
    /// deadline of the attempt. It must stop promptly when the token fires, and release what it
    /// opened before it throws.
    /// </param>
    /// <param name="policy">The number and the length of the attempts.</param>
    /// <param name="time">The source of time for the deadlines and the waits.</param>
    /// <param name="log">Receives a message for each failed attempt.</param>
    /// <param name="cancellationToken">Ends the attempts.</param>
    /// <returns>What the successful attempt returned.</returns>
    /// <exception cref="AcaiaException">
    /// From the last attempt, or with <see cref="AcaiaErrorKind.ConnectionTimedOut"/> when it took too long.
    /// </exception>
    /// <exception cref="OperationCanceledException">When the caller is cancelled.</exception>
    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, Action, Task<T>> attempt,
        ConnectionAttemptPolicy policy,
        TimeProvider time,
        ILogger log,
        CancellationToken cancellationToken)
        where T : class
    {
        using var overall = new CancellationTokenSource(policy.Timeout, time);
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, overall.Token);
        var limits = new Limits(limited.Token, overall, cancellationToken);
        for (var number = 1; ; number++)
        {
            var failure = await TryAsync(attempt, policy, time, limits).ConfigureAwait(false);
            if (failure.Result is { } result)
            {
                return result;
            }
            var error = failure.Error!;
            if (number >= policy.Attempts || overall.IsCancellationRequested || !IsRetryable(error))
            {
                throw error;
            }
            log.LogWarning(error, "connection attempt {Number} failed, trying again", number);
            await WaitAsync(policy.RetryDelay, time, limits).ConfigureAwait(false);
        }
    }

    /// <summary>Whether an attempt that failed with this error may succeed when it is made again.</summary>
    public static bool IsRetryable(AcaiaException error) =>
        error.Kind is AcaiaErrorKind.ConnectionFailed or AcaiaErrorKind.ConnectionTimedOut;

    /// <summary>Makes one attempt under its own deadline, and returns its result or its error.</summary>
    private static async Task<(T? Result, AcaiaException? Error)> TryAsync<T>(
        Func<CancellationToken, Action, Task<T>> attempt,
        ConnectionAttemptPolicy policy,
        TimeProvider time,
        Limits limits)
        where T : class
    {
        using var deadline = new AttemptDeadline(policy.AttemptTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limits.Token, deadline.Token);
        try
        {
            return (await attempt(linked.Token, deadline.Lift).ConfigureAwait(false), null);
        }
        catch (Exception error)
        {
            // Decide by which token fired, not by the type of the error: Windows can report a
            // cancelled operation as a failure.
            limits.Caller.ThrowIfCancellationRequested();
            if (deadline.Token.IsCancellationRequested || limits.Overall.IsCancellationRequested)
            {
                return (default, new AcaiaException(AcaiaErrorKind.ConnectionTimedOut, error));
            }
            return (default, error as AcaiaException ?? new AcaiaException(AcaiaErrorKind.ConnectionFailed, error));
        }
    }

    /// <summary>Waits between two attempts, and reports the end of the overall timeout as a timeout.</summary>
    private static async Task WaitAsync(TimeSpan delay, TimeProvider time, Limits limits)
    {
        try
        {
            await Task.Delay(delay, time, limits.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!limits.Caller.IsCancellationRequested)
        {
            throw new AcaiaException(AcaiaErrorKind.ConnectionTimedOut, error);
        }
    }

    /// <summary>What ends the attempts.</summary>
    /// <param name="Token">Fires when the caller is cancelled or the overall timeout ends.</param>
    /// <param name="Overall">Fires when the overall timeout ends.</param>
    /// <param name="Caller">The caller's token.</param>
    private sealed record Limits(CancellationToken Token, CancellationTokenSource Overall, CancellationToken Caller);

    /// <summary>
    /// The deadline of one attempt. It can be lifted once the connection is made, also from another
    /// thread and after the attempt has ended.
    /// </summary>
    private sealed class AttemptDeadline : IDisposable
    {
        private readonly Lock gate = new();
        private readonly CancellationTokenSource source;
        private bool disposed;

        /// <summary>Starts the deadline.</summary>
        public AttemptDeadline(TimeSpan timeout, TimeProvider time)
        {
            source = new CancellationTokenSource(timeout, time);
            Token = source.Token;
        }

        /// <summary>Fires when the deadline ends.</summary>
        public CancellationToken Token { get; }

        /// <summary>Lifts the deadline unless it has already ended. Does nothing after the attempt ended.</summary>
        public void Lift()
        {
            lock (gate)
            {
                if (!disposed)
                {
                    source.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
                }
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                source.Dispose();
            }
        }
    }
}
