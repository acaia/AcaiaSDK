#if WINDOWS
using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;
using Acaia.Sdk.Support;
using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Acaia.Sdk;

/// <summary>The Bluetooth central of Windows.</summary>
public sealed partial class AcaiaCentral
{
    /// <summary>Creates a central that reaches scales over Bluetooth Low Energy, with the Windows Bluetooth API.</summary>
    /// <remarks>
    /// Requires Windows 10 version 2004 (build 19041) or later and a Bluetooth Low Energy adapter.
    /// A packaged app declares the <c>bluetooth</c> device capability in its manifest.
    /// </remarks>
    /// <param name="loggerFactory">Receives the SDK's log messages. By default they are dropped.</param>
    public AcaiaCentral(ILoggerFactory? loggerFactory = null)
        : this(BluetoothTransport(loggerFactory ?? NullLoggerFactory.Instance), SessionTiming.Standard, TimeProvider.System, loggerFactory ?? NullLoggerFactory.Instance)
    {
    }

    /// <summary>The Windows Bluetooth transport, which reports only the names of supported scales.</summary>
    private static WindowsBluetoothTransport BluetoothTransport(ILoggerFactory loggerFactory) => new(
        name => ScaleModels.FromAdvertisedName(name) is not null,
        loggerFactory.CreateLogger(LogCategories.Bluetooth));
}
#endif
