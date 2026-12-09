using System.Globalization;
using Acaia.Sdk;

namespace Acaia.Example.ConsoleApp;

/// <summary>Scans for scales and lets the user choose one.</summary>
internal static class ScalePicker
{
    /// <summary>Scans for a while, lists the scales found, and asks which one to use.</summary>
    /// <param name="central">The central to scan with.</param>
    /// <param name="scanTime">How long to scan.</param>
    /// <param name="cancellationToken">Ends the scan and the question.</param>
    /// <returns>The chosen scale, or <see langword="null"/> when none was found or chosen.</returns>
    /// <exception cref="AcaiaException">When scanning is not possible.</exception>
    public static async Task<DiscoveredScale?> PickAsync(AcaiaCentral central, TimeSpan scanTime, CancellationToken cancellationToken)
    {
        Console.WriteLine($"Scanning for {scanTime.TotalSeconds:0.#} s...");
        var scales = await ScanAsync(central, scanTime, cancellationToken);
        if (scales.Count == 0)
        {
            Console.WriteLine("No scale found. Switch the scale on, bring it close, and try again.");
            return null;
        }
        for (var index = 0; index < scales.Count; index++)
        {
            var scale = scales[index];
            var signal = scale.Rssi is { } rssi ? $"{rssi} dBm" : "signal unknown";
            Console.WriteLine($"  {index + 1}. {scale.Name}  {scale.Id:X12}  {signal}");
        }
        return scales.Count == 1 ? scales[0] : await AskAsync(scales, cancellationToken);
    }

    /// <summary>Collects the scales a scan reports during a given time, the strongest signal first.</summary>
    private static async Task<List<DiscoveredScale>> ScanAsync(AcaiaCentral central, TimeSpan scanTime, CancellationToken cancellationToken)
    {
        var found = new Dictionary<ulong, DiscoveredScale>();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(scanTime);
        try
        {
            await foreach (var scale in central.ScanAsync(timer.Token))
            {
                if (!found.ContainsKey(scale.Id))
                {
                    Console.WriteLine($"Found {scale.Name}");
                }
                found[scale.Id] = scale;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The scan time is over, which is how this scan ends.
        }
        return [.. found.Values.OrderByDescending(scale => scale.Rssi ?? int.MinValue)];
    }

    /// <summary>Asks for the number of a scale until a valid one is given.</summary>
    private static async Task<DiscoveredScale?> AskAsync(IReadOnlyList<DiscoveredScale> scales, CancellationToken cancellationToken)
    {
        while (true)
        {
            Console.Write($"Choose a scale (1-{scales.Count}): ");
            var line = await ConsoleLines.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return null;
            }
            if (int.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= scales.Count)
            {
                return scales[number - 1];
            }
        }
    }
}
