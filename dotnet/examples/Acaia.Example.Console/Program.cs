using Acaia.Example.ConsoleApp;
using Acaia.Sdk;
using Microsoft.Extensions.Logging;

// A console application that scans for a scale, connects to it, shows its readings, and sends
// commands from the keyboard. It runs on Linux with BlueZ, on Windows, and anywhere with --simulated.

if (Options.Parse(args) is not { } options)
{
    Console.WriteLine(Options.Usage);
    return args.Contains("--help") ? 0 : 2;
}

using var loggerFactory = LoggerFactory.Create(builder =>
{
    builder.AddSimpleConsole(console => console.TimestampFormat = "HH:mm:ss.fff ");
    builder.SetMinimumLevel(options.Verbose ? LogLevel.Debug : LogLevel.None);
});
using var quit = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    // Ctrl+C disconnects cleanly instead of ending the process at once.
    args.Cancel = true;
    quit.Cancel();
};

var central = options.Simulated ? AcaiaCentral.Simulated(loggerFactory) : new AcaiaCentral(loggerFactory);
Console.WriteLine(options.Simulated ? "Using the simulated scale." : "Using Bluetooth.");
try
{
    var chosen = await ScalePicker.PickAsync(central, options.ScanTime, quit.Token);
    if (chosen is null)
    {
        return 1;
    }
    return await LiveSession.RunAsync(central, chosen, quit.Token) ? 0 : 1;
}
catch (AcaiaException error)
{
    Console.WriteLine();
    Console.WriteLine($"Error: {error.Message} ({error.Kind}{(error.Issue is { } issue ? $", {issue}" : string.Empty)})");
    Console.WriteLine(Hints.For(error));
    return 1;
}
catch (OperationCanceledException) when (quit.IsCancellationRequested)
{
    Console.WriteLine();
    Console.WriteLine("Stopped.");
    return 0;
}
