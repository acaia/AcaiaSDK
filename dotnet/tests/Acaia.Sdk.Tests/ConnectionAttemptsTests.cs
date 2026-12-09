using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Acaia.Sdk.Tests;

/// <summary>The attempts to open a link: which failures are tried again, and how the deadlines apply.</summary>
public sealed class ConnectionAttemptsTests
{
    /// <summary>The deadlines of the attempts. They pass on a fake clock, not in real time.</summary>
    private static readonly ConnectionAttemptPolicy Quick = new(
        Attempts: 2,
        AttemptTimeout: TimeSpan.FromMilliseconds(200),
        RetryDelay: TimeSpan.FromMilliseconds(10),
        Timeout: TimeSpan.FromMilliseconds(1_000));

    /// <summary>The result of a successful attempt.</summary>
    private readonly object opened = new();

    /// <summary>
    /// The clock of the deadlines and the waits. A test moves it forward, so a slow machine cannot
    /// make a deadline end early or late.
    /// </summary>
    private readonly FakeTimeProvider time = new();

    /// <summary>The number of attempts made.</summary>
    private int calls;

    /// <summary>Runs the attempts, each of which runs <paramref name="attempt"/> with its number.</summary>
    private Task<object> Run(Func<int, CancellationToken, Task<object>> attempt, CancellationToken cancellationToken = default) =>
        Run((number, token, _) => attempt(number, token), cancellationToken);

    /// <summary>
    /// Runs the attempts, each of which runs <paramref name="attempt"/> with its number and the
    /// action that reports its connection. Moves the clock forward until the attempts end.
    /// </summary>
    private async Task<object> Run(Func<int, CancellationToken, Action, Task<object>> attempt, CancellationToken cancellationToken = default)
    {
        var attempts = ConnectionAttempts.RunAsync(
            (token, connected) => attempt(Interlocked.Increment(ref calls), token, connected),
            Quick,
            time,
            NullLogger.Instance,
            cancellationToken);
        await time.RunUntil(attempts);
        return await attempts;
    }

    [Fact]
    public async Task AFailedFirstAttemptIsTriedAgain()
    {
        var result = await Run((number, _) => number == 1
            ? throw new AcaiaException(AcaiaErrorKind.ConnectionFailed)
            : Task.FromResult(opened));
        Assert.Same(opened, result);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task AnAttemptThatHangsEndsAtItsDeadlineAndIsTriedAgain()
    {
        CancellationToken first = default;
        var result = await Run(async (number, token) =>
        {
            if (number == 1)
            {
                first = token;
                await Task.Delay(Timeout.Infinite, token);
            }
            return opened;
        });
        Assert.Same(opened, result);
        Assert.True(first.IsCancellationRequested);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task AnAttemptThatHasConnectedOutlastsItsDeadline()
    {
        var result = await Run(async (_, token, connected) =>
        {
            connected();
            // Longer than the attempt deadline, as discovery is on some models.
            await Task.Delay(Quick.AttemptTimeout * 2, time, token);
            return opened;
        });
        Assert.Same(opened, result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AConnectedAttemptThatHangsEndsAtTheOverallTimeoutAndIsNotTriedAgain()
    {
        var started = time.GetTimestamp();
        var error = await Assert.ThrowsAsync<AcaiaException>(() =>
            Run(async (_, token, connected) =>
            {
                connected();
                await Task.Delay(Timeout.Infinite, token);
                return opened;
            }));
        Assert.Equal(AcaiaErrorKind.ConnectionTimedOut, error.Kind);
        Assert.Equal(1, calls);
        Assert.True(time.GetElapsedTime(started) >= Quick.Timeout);
    }

    [Fact]
    public async Task ReportingTheConnectionAfterTheAttemptEndedIsHarmless()
    {
        Action? late = null;
        var result = await Run((_, _, connected) =>
        {
            late = connected;
            return Task.FromResult(opened);
        });
        Assert.Same(opened, result);
        late!();
    }

    [Fact]
    public async Task TheLastFailureIsReportedWhenTheAttemptsRunOut()
    {
        var error = await Assert.ThrowsAsync<AcaiaException>(() =>
            Run((_, _) => throw new AcaiaException(AcaiaErrorKind.ConnectionFailed)));
        Assert.Equal(AcaiaErrorKind.ConnectionFailed, error.Kind);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task AHungLastAttemptIsReportedAsATimeout()
    {
        var error = await Assert.ThrowsAsync<AcaiaException>(() =>
            Run(async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return opened;
            }));
        Assert.Equal(AcaiaErrorKind.ConnectionTimedOut, error.Kind);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(AcaiaErrorKind.ServiceNotFound)]
    [InlineData(AcaiaErrorKind.ScaleNotFound)]
    public async Task AFailureThatRepeatingCannotFixIsNotTriedAgain(AcaiaErrorKind kind)
    {
        var error = await Assert.ThrowsAsync<AcaiaException>(() => Run((_, _) => throw new AcaiaException(kind)));
        Assert.Equal(kind, error.Kind);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task UnavailableBluetoothIsNotTriedAgain()
    {
        var error = await Assert.ThrowsAsync<AcaiaException>(() =>
            Run((_, _) => throw new AcaiaException(BluetoothIssue.Unauthorized)));
        Assert.Equal(BluetoothIssue.Unauthorized, error.Issue);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AnUnexpectedErrorBecomesAConnectionFailureAndIsTriedAgain()
    {
        var error = await Assert.ThrowsAsync<AcaiaException>(() =>
            Run((_, _) => throw new InvalidOperationException("from Windows")));
        Assert.Equal(AcaiaErrorKind.ConnectionFailed, error.Kind);
        Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CancellingTheCallerEndsTheAttemptsEvenWhenTheAttemptReportsAFailure()
    {
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(async (_, token) =>
        {
            await cancellation.CancelAsync();
            // Windows can report a cancelled operation as a failure.
            throw new AcaiaException(AcaiaErrorKind.ConnectionFailed);
        }, cancellation.Token));
        Assert.Equal(1, calls);
    }
}
