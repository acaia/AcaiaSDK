#if !WINDOWS
using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;
using Acaia.Sdk.Support;
using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Acaia.Sdk;

/// <summary>The Bluetooth central of Linux, in the target that is not specific to Windows.</summary>
public sealed partial class AcaiaCentral
{
    /// <summary>
    /// Creates a central that reaches scales over Bluetooth Low Energy. On Linux it uses BlueZ, the
    /// Bluetooth service of Linux, on the system D-Bus.
    /// </summary>
    /// <remarks>
    /// Requires BlueZ 5.55 or later, a Bluetooth Low Energy adapter, and permission to call BlueZ
    /// on the system bus. On other operating systems, scanning and connecting fail with an
    /// <see cref="AcaiaException"/> of kind <see cref="AcaiaErrorKind.BluetoothUnavailable"/> and
    /// issue <see cref="BluetoothIssue.Unsupported"/>: on Windows, target
    /// <c>net10.0-windows10.0.19041.0</c> to use the Windows Bluetooth API.
    /// </remarks>
    /// <param name="loggerFactory">Receives the SDK's log messages. By default they are dropped.</param>
    public AcaiaCentral(ILoggerFactory? loggerFactory = null)
        : this(loggerFactory, systemBusAddress: null)
    {
    }

    /// <summary>Creates a central that reaches BlueZ on a given bus, for tests.</summary>
    /// <param name="loggerFactory">Receives the SDK's log messages. By default they are dropped.</param>
    /// <param name="systemBusAddress">The D-Bus address of the system bus, or <see langword="null"/> for the usual one.</param>
    internal AcaiaCentral(ILoggerFactory? loggerFactory, string? systemBusAddress)
        : this(
            BluetoothTransport(loggerFactory ?? NullLoggerFactory.Instance, systemBusAddress),
            SessionTiming.Standard,
            TimeProvider.System,
            loggerFactory ?? NullLoggerFactory.Instance)
    {
    }

    /// <summary>The BlueZ transport on Linux, which reports only the names of supported scales, and none elsewhere.</summary>
    private static IScaleTransport BluetoothTransport(ILoggerFactory loggerFactory, string? systemBusAddress)
    {
        var log = loggerFactory.CreateLogger(LogCategories.Bluetooth);
        if (OperatingSystem.IsLinux())
        {
            return new LinuxBluetoothTransport(name => ScaleModels.FromAdvertisedName(name) is not null, log, systemBusAddress);
        }
        return new UnsupportedBluetoothTransport(log);
    }
}
#endif
