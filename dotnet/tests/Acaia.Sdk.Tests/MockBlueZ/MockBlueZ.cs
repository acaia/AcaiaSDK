using System.ComponentModel;
using System.Diagnostics;

namespace Acaia.Sdk.Tests;

/// <summary>
/// A private D-Bus daemon with the bluez5 template of python-dbusmock on it, and a scale that
/// <c>mock_scale.py</c> sets up. Each instance has its own daemon and mock.
/// </summary>
internal sealed class MockBlueZ : IDisposable
{
    /// <summary>Set to <c>1</c> to fail, instead of skip, when dbus-daemon or python-dbusmock is missing, as CI does.</summary>
    public const string RequireVariable = "ACAIA_REQUIRE_MOCK_BLUEZ";

    private static readonly Lazy<string?> MissingTools = new(FindMissingTools);
    private static readonly string Script = Path.Combine(AppContext.BaseDirectory, "MockBlueZ", "mock_scale.py");

    private readonly Process daemon;
    private readonly Process service;

    private MockBlueZ(Process daemon, string address, Process service)
    {
        this.daemon = daemon;
        Address = address;
        this.service = service;
    }

    /// <summary>Why the tests cannot run here, or <see langword="null"/> when they can or must.</summary>
    public static string? SkipReason =>
        Environment.GetEnvironmentVariable(RequireVariable) == "1" ? null : MissingTools.Value;

    /// <summary>The D-Bus address of the private bus.</summary>
    public string Address { get; }

    /// <summary>Starts a daemon and the mock, and sets up the scale.</summary>
    public static MockBlueZ Start()
    {
        var daemon = Process.Start(Command("dbus-daemon", "--session", "--nofork", "--print-address=1"))
            ?? throw new InvalidOperationException("dbus-daemon did not start");
        var address = daemon.StandardOutput.ReadLine()
            ?? throw new InvalidOperationException("dbus-daemon printed no address");
        var start = Command("python3", "-m", "dbusmock", "--template", "bluez5", "--system");
        start.Environment["DBUS_SYSTEM_BUS_ADDRESS"] = address;
        var service = Process.Start(start) ?? throw new InvalidOperationException("python-dbusmock did not start");
        // Read and drop what the processes print, so that a full pipe never blocks them.
        service.BeginOutputReadLine();
        service.BeginErrorReadLine();
        daemon.BeginErrorReadLine();
        var mock = new MockBlueZ(daemon, address, service);
        mock.Run("init");
        return mock;
    }

    /// <summary>Runs a command of <c>mock_scale.py</c>, and returns the lines it printed.</summary>
    /// <exception cref="InvalidOperationException">When the command fails.</exception>
    public IReadOnlyList<string> Run(string command)
    {
        var run = Command("python3", Script, command);
        run.Environment["DBUS_SYSTEM_BUS_ADDRESS"] = Address;
        using var process = Process.Start(run) ?? throw new InvalidOperationException("python3 did not start");
        var output = process.StandardOutput.ReadToEnd();
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"mock_scale.py {command} failed with {process.ExitCode}: {errors}");
        }
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Ends the mock, so that <c>org.bluez</c> loses its owner, as when <c>bluetoothd</c> stops.</summary>
    public void StopService()
    {
        service.Kill();
        service.WaitForExit();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var process in new[] { service, daemon })
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit();
            }
            process.Dispose();
        }
    }

    /// <summary>A command whose output is read, and whose input is not the console.</summary>
    private static ProcessStartInfo Command(string file, params string[] arguments)
    {
        var start = new ProcessStartInfo(file, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        return start;
    }

    /// <summary>Checks that dbus-daemon and python-dbusmock can be run.</summary>
    private static string? FindMissingTools()
    {
        const string Missing = "needs dbus-daemon and python3-dbusmock; install them to run the BlueZ integration tests";
        if (OperatingSystem.IsWindows())
        {
            return "the BlueZ integration tests run on Linux";
        }
        try
        {
            return Succeeds("dbus-daemon", "--version") && Succeeds("python3", "-c", "import dbus, dbusmock") ? null : Missing;
        }
        catch (Win32Exception)
        {
            return Missing;
        }
    }

    /// <summary>Whether a command exits with success.</summary>
    private static bool Succeeds(string file, params string[] arguments)
    {
        using var process = Process.Start(Command(file, arguments));
        if (process is null)
        {
            return false;
        }
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0;
    }
}

/// <summary>A test against <see cref="MockBlueZ"/>, skipped, with the reason, where it cannot run.</summary>
public sealed class MockBlueZFactAttribute : FactAttribute
{
    /// <summary>Skips the test when dbus-daemon or python-dbusmock is missing.</summary>
    public MockBlueZFactAttribute()
    {
        if (MockBlueZ.SkipReason is { } reason)
        {
            Skip = reason;
        }
    }
}
