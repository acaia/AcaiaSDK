using System.Runtime.CompilerServices;
using Acaia.Sdk;

namespace Acaia.Example.ConsoleApp;

/// <summary>Connects to a scale, shows its readings, and sends the commands the user types.</summary>
internal static class LiveSession
{
    /// <summary>The keys and what they do.</summary>
    private const string KeyHelp = "Keys: t tare, s start timer, x stop timer, r reset timer, u request status, q quit.";

    /// <summary>The weight every 0.1 s, the timer every 0.2 s, and the battery level every 20 s.</summary>
    private static readonly EventIntervals Intervals = new(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(20));

    /// <summary>Connects, runs until the user quits or the connection ends, and disconnects.</summary>
    /// <param name="central">The central that found the scale.</param>
    /// <param name="chosen">The scale.</param>
    /// <param name="quit">Ends the session, for example on Ctrl+C.</param>
    /// <returns><see langword="true"/> when the user ended the session, <see langword="false"/> when the connection was lost.</returns>
    /// <exception cref="AcaiaException">When the connection cannot be established.</exception>
    public static async Task<bool> RunAsync(AcaiaCentral central, DiscoveredScale chosen, CancellationToken quit)
    {
        Console.WriteLine($"Connecting to {chosen.Name}...");
        var scale = await central.ConnectAsync(chosen, Intervals, quit);
        await using (scale)
        {
            Console.WriteLine($"Connected to {scale.Name}.{(scale.HasTimer ? string.Empty : " This scale has no timer.")}");
            Console.WriteLine(KeyHelp);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(quit);
            var display = new LiveDisplay(scale.HasTimer);
            var lost = new LossFlag();
            Task[] followers =
            [
                FollowAsync(scale.WeightUpdates(stop.Token), display.Show, stop.Token),
                FollowAsync(scale.TimerUpdates(stop.Token), display.Show, stop.Token),
                FollowAsync(scale.BatteryUpdates(stop.Token), display.ShowBattery, stop.Token),
                FollowAsync(scale.StatusUpdates(stop.Token), display.Show, stop.Token),
                FollowAsync(scale.ConnectionStates(stop.Token), state => OnConnectionState(state, display, stop, lost), stop.Token),
                display.RunAsync(stop.Token),
            ];
            await HandleKeysAsync(scale, display, stop.Token);
            await stop.CancelAsync();
            await scale.DisconnectAsync();
            await Task.WhenAll(followers);
            Console.WriteLine("Disconnected.");
            return !lost.IsSet;
        }
    }

    /// <summary>Ends the session when the connection ends.</summary>
    private static void OnConnectionState(ConnectionState state, LiveDisplay display, CancellationTokenSource stop, LossFlag lost)
    {
        if (state.Reason is DisconnectReason.ConnectionLost)
        {
            lost.Set();
            display.Note("The connection to the scale was lost.");
            stop.Cancel();
        }
    }

    /// <summary>Reads an update sequence until it ends or the session stops.</summary>
    private static async Task FollowAsync<T>(IAsyncEnumerable<T> updates, Action<T> show, CancellationToken stop)
    {
        try
        {
            await foreach (var update in updates)
            {
                show(update);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The session ended, which ends the sequence.
        }
    }

    /// <summary>Sends the command of each key until the user quits or the session stops.</summary>
    private static async Task HandleKeysAsync(AcaiaScale scale, LiveDisplay display, CancellationToken stop)
    {
        try
        {
            await foreach (var key in ReadKeysAsync(stop))
            {
                if (char.ToLowerInvariant(key) == 'q')
                {
                    return;
                }
                await SendAsync(scale, display, char.ToLowerInvariant(key), stop);
            }
            // The input ended. The session goes on until Ctrl+C or the end of the connection.
            await Task.Delay(Timeout.Infinite, stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Ctrl+C, or the connection ended.
        }
    }

    /// <summary>Sends the command of one key, and reports a failure.</summary>
    private static async Task SendAsync(AcaiaScale scale, LiveDisplay display, char key, CancellationToken stop)
    {
        (string Name, Func<CancellationToken, Task> Send)? command = key switch
        {
            't' => ("Tare", scale.TareAsync),
            's' => ("Start timer", scale.StartTimerAsync),
            'x' => ("Stop timer", scale.StopTimerAsync),
            'r' => ("Reset timer", scale.ResetTimerAsync),
            'u' => ("Status request", scale.RequestStatusAsync),
            _ => null,
        };
        if (command is not { } chosen)
        {
            if (!char.IsWhiteSpace(key))
            {
                display.Note(KeyHelp);
            }
            return;
        }
        try
        {
            await chosen.Send(stop);
            display.Note($"{chosen.Name} sent.");
        }
        catch (AcaiaException error)
        {
            display.Note($"{chosen.Name} failed: {error.Message}");
        }
    }

    /// <summary>The keys the user presses, or the characters of the lines of redirected input.</summary>
    private static async IAsyncEnumerable<char> ReadKeysAsync([EnumeratorCancellation] CancellationToken stop)
    {
        if (Console.IsInputRedirected)
        {
            while (await ConsoleLines.ReadLineAsync(stop) is { } line)
            {
                foreach (var key in line)
                {
                    yield return key;
                }
            }
            yield break;
        }
        while (true)
        {
            if (Console.KeyAvailable)
            {
                yield return Console.ReadKey(intercept: true).KeyChar;
                continue;
            }
            await Task.Delay(50, stop);
        }
    }

    /// <summary>Records that the connection was lost.</summary>
    private sealed class LossFlag
    {
        private volatile bool isSet;

        /// <summary>Whether the connection was lost.</summary>
        public bool IsSet => isSet;

        /// <summary>Records the loss.</summary>
        public void Set() => isSet = true;
    }
}
