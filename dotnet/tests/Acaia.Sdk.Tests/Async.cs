using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;

namespace Acaia.Sdk.Tests;

/// <summary>Helpers for asynchronous tests. They poll; correctness never depends on how long a sleep is.</summary>
internal static class Async
{
    /// <summary>The longest real time a helper waits.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>Polls a condition until it holds or the timeout passes.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>Whether the condition held in time.</returns>
    public static async Task<bool> Eventually(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < Timeout)
        {
            if (condition())
            {
                return true;
            }
            await Task.Delay(5);
        }
        return condition();
    }

    /// <summary>Returns the first element of a sequence that matches.</summary>
    /// <exception cref="TimeoutException">When none arrives in time.</exception>
    public static async Task<T> FirstAsync<T>(IAsyncEnumerable<T> source, Func<T, bool>? matches = null)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        try
        {
            await foreach (var value in source.WithCancellation(timeout.Token))
            {
                if (matches is null || matches(value))
                {
                    return value;
                }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException("No matching value arrived in time.");
        }
        throw new InvalidOperationException("The sequence ended without a matching value.");
    }

    /// <summary>
    /// Starts enumerating a sequence at once and collects it until it ends. The subscription is open
    /// when this method returns.
    /// </summary>
    public static Task<List<T>> Collect<T>(IAsyncEnumerable<T> source)
    {
        return Run();

        async Task<List<T>> Run()
        {
            var values = new List<T>();
            await foreach (var value in source)
            {
                values.Add(value);
            }
            return values;
        }
    }

    /// <summary>Moves a fake clock forward in steps until a task completes.</summary>
    /// <exception cref="TimeoutException">When the task does not complete within the real-time timeout.</exception>
    public static async Task RunUntil(this FakeTimeProvider time, Task task, int stepMilliseconds = 10)
    {
        await time.AdvanceUntil(() => task.IsCompleted, stepMilliseconds);
        await task;
    }

    /// <summary>Moves a fake clock forward in steps until a condition holds.</summary>
    /// <exception cref="TimeoutException">When the condition does not hold within the real-time timeout.</exception>
    public static async Task AdvanceUntil(this FakeTimeProvider time, Func<bool> condition, int stepMilliseconds = 10)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > Timeout)
            {
                throw new TimeoutException("The condition did not hold in time.");
            }
            time.Advance(TimeSpan.FromMilliseconds(stepMilliseconds));
            await Task.Delay(1);
        }
    }
}
