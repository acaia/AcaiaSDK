using System.Globalization;

namespace Acaia.Example.ConsoleApp;

/// <summary>The command line options.</summary>
/// <param name="Simulated">Whether to use the simulated scale instead of Bluetooth.</param>
/// <param name="ScanTime">How long to scan before listing the scales.</param>
/// <param name="Verbose">Whether to print the SDK's log messages.</param>
internal sealed record Options(bool Simulated, TimeSpan ScanTime, bool Verbose)
{
    /// <summary>The usage text.</summary>
    public const string Usage = """
        Usage: Acaia.Example.Console [--simulated] [--scan-seconds N] [--verbose]

          --simulated       Use the simulated scale of the SDK instead of Bluetooth.
          --scan-seconds N  Scan for N seconds before listing the scales. The default is 5.
          --verbose         Print the log messages of the SDK.
          --help            Print this text.
        """;

    /// <summary>The default scan time.</summary>
    private static readonly TimeSpan DefaultScanTime = TimeSpan.FromSeconds(5);

    /// <summary>Parses the arguments.</summary>
    /// <param name="args">The command line arguments.</param>
    /// <returns>The options, or <see langword="null"/> when the arguments are not valid or ask for help.</returns>
    public static Options? Parse(IReadOnlyList<string> args)
    {
        var options = new Options(false, DefaultScanTime, false);
        for (var index = 0; index < args.Count; index++)
        {
            switch (args[index])
            {
                case "--simulated":
                    options = options with { Simulated = true };
                    break;
                case "--verbose":
                    options = options with { Verbose = true };
                    break;
                case "--scan-seconds" when index + 1 < args.Count && ParseSeconds(args[index + 1]) is { } time:
                    options = options with { ScanTime = time };
                    index++;
                    break;
                default:
                    return null;
            }
        }
        return options;
    }

    /// <summary>Parses a positive number of seconds.</summary>
    private static TimeSpan? ParseSeconds(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0 && seconds <= 600
            ? TimeSpan.FromSeconds(seconds)
            : null;
}
