using System.Globalization;
using Acaia.Sdk;

namespace Acaia.Example.ConsoleApp;

/// <summary>
/// Shows the latest readings of a scale on one line. In a terminal the line is redrawn in place;
/// when the output is redirected, a line is printed every second instead.
/// </summary>
internal sealed class LiveDisplay
{
    /// <summary>How often the line is redrawn in a terminal.</summary>
    private static readonly TimeSpan TerminalInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>How often a line is printed when the output is redirected.</summary>
    private static readonly TimeSpan RedirectedInterval = TimeSpan.FromSeconds(1);

    private readonly Lock gate = new();
    private readonly bool hasTimer;
    private readonly bool inPlace = !Console.IsOutputRedirected;
    private Weight? weight;
    private ScaleTimer? timer;
    private int? battery;
    private ScaleStatus? status;
    private int lastLength;

    /// <summary>Creates the display.</summary>
    /// <param name="hasTimer">Whether the scale has a timer.</param>
    public LiveDisplay(bool hasTimer) => this.hasTimer = hasTimer;

    /// <summary>Records the latest weight.</summary>
    public void Show(Weight value) => Set(() => weight = value);

    /// <summary>Records the latest timer.</summary>
    public void Show(ScaleTimer value) => Set(() => timer = value);

    /// <summary>Records the latest battery level.</summary>
    public void ShowBattery(int percent) => Set(() => battery = percent);

    /// <summary>Records the latest status, and prints it on a line of its own when it changed.</summary>
    /// <remarks>The scale also sends its status by itself, so an unchanged status is not printed again.</remarks>
    public void Show(ScaleStatus value)
    {
        var changed = false;
        Set(() =>
        {
            changed = status != value;
            status = value;
        });
        if (!changed)
        {
            return;
        }
        var unit = value.Unit is { } known ? Unit(known) : "not reported";
        Note($"Status: battery {value.BatteryPercent}%, unit {unit}");
    }

    /// <summary>Prints a message on a line of its own, above the live line.</summary>
    public void Note(string message)
    {
        lock (gate)
        {
            ClearLine();
            Console.WriteLine(message);
            Draw();
        }
    }

    /// <summary>Redraws the live line until the token fires.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var ticks = new PeriodicTimer(inPlace ? TerminalInterval : RedirectedInterval);
        try
        {
            while (await ticks.WaitForNextTickAsync(cancellationToken))
            {
                lock (gate)
                {
                    Draw();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The session ended, which ends the display.
        }
        lock (gate)
        {
            ClearLine();
        }
    }

    /// <summary>Updates a reading under the lock.</summary>
    private void Set(Action update)
    {
        lock (gate)
        {
            update();
        }
    }

    /// <summary>Draws the live line. Called under the lock.</summary>
    private void Draw()
    {
        var line = Line();
        if (!inPlace)
        {
            Console.WriteLine(line);
            return;
        }
        Console.Write("\r" + line.PadRight(lastLength));
        lastLength = line.Length;
    }

    /// <summary>Clears the live line in a terminal. Called under the lock.</summary>
    private void ClearLine()
    {
        if (inPlace && lastLength > 0)
        {
            Console.Write("\r" + new string(' ', lastLength) + "\r");
            lastLength = 0;
        }
    }

    /// <summary>The text of the live line.</summary>
    private string Line()
    {
        var weightText = weight is { } w
            ? w.Value.ToString("F" + w.DecimalPlaces.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) + " " + Unit(w.Unit) + (w.IsStable ? string.Empty : " ~")
            : "-";
        var timerText = !hasTimer ? "none" : timer is { } t ? $"{t.Elapsed:m\\:ss\\.f} {t.State?.ToString() ?? string.Empty}".TrimEnd() : "-";
        var batteryText = battery is { } b ? $"{b}%" : "-";
        var unitText = status?.Unit is { } u ? Unit(u) : "-";
        return $"Weight {weightText} | Timer {timerText} | Battery {batteryText} | Unit {unitText}";
    }

    /// <summary>The symbol of a unit.</summary>
    private static string Unit(WeightUnit unit) => unit == WeightUnit.Grams ? "g" : "oz";
}
