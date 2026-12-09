#if !WINDOWS
using Microsoft.Extensions.Logging;

namespace Acaia.Sdk.Transport;

/// <summary>
/// Waits for D-Bus calls, which cannot be cancelled once sent. A call that is given up on keeps
/// running, and its failure is logged instead of being left unobserved.
/// </summary>
internal static class BlueZCalls
{
    /// <summary>Waits for a call until the token fires.</summary>
    public static async Task WaitAsync(Task call, ILogger log, CancellationToken cancellationToken)
    {
        try
        {
            await call.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ObserveAbandoned(call, log);
            throw;
        }
    }

    /// <summary>Waits for a call that returns a value until the token fires.</summary>
    public static async Task<T> WaitAsync<T>(Task<T> call, ILogger log, CancellationToken cancellationToken)
    {
        try
        {
            return await call.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ObserveAbandoned(call, log);
            throw;
        }
    }

    /// <summary>Waits for a call for a limited time.</summary>
    /// <exception cref="TimeoutException">When the call does not finish in time.</exception>
    public static async Task WaitAsync(Task call, TimeSpan timeout, ILogger log)
    {
        try
        {
            await call.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            ObserveAbandoned(call, log);
            throw;
        }
    }

    /// <summary>Logs the failure of a call that was given up on.</summary>
    private static void ObserveAbandoned(Task call, ILogger log) =>
        _ = call.ContinueWith(
            task => log.LogDebug(task.Exception, "an abandoned BlueZ call failed"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
#endif
