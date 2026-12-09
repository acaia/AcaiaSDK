namespace Acaia.Example.ConsoleApp;

/// <summary>Reads lines of the standard input in a way that a token can cancel at once.</summary>
/// <remarks>
/// <c>Console.In.ReadLineAsync(token)</c> does not stop when the token fires: it waits for the
/// next line. Here one read at a time runs on a thread of its own, and the caller waits for it or
/// for the token, whichever comes first. A read that the token interrupted goes on, and its line
/// goes to the next caller, so no line is lost.
/// </remarks>
internal static class ConsoleLines
{
    private static readonly Lock Gate = new();
    private static Task<string?>? pending;

    /// <summary>Reads the next line.</summary>
    /// <param name="cancellationToken">Ends the wait at once.</param>
    /// <returns>The line, or <see langword="null"/> at the end of the input.</returns>
    /// <exception cref="OperationCanceledException">When the token fires first.</exception>
    public static async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        Task<string?> read;
        lock (Gate)
        {
            read = pending ??= Task.Factory.StartNew(
                Console.In.ReadLine,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
        var line = await read.WaitAsync(cancellationToken);
        lock (Gate)
        {
            if (pending == read)
            {
                pending = null;
            }
        }
        return line;
    }
}
