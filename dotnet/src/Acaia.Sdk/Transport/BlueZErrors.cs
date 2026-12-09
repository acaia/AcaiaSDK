#if !WINDOWS
using System.Net.Sockets;
using Tmds.DBus.Protocol;

namespace Acaia.Sdk.Transport;

/// <summary>Converts the errors of D-Bus and BlueZ to <see cref="AcaiaException"/>.</summary>
internal static class BlueZErrors
{
    /// <summary>The D-Bus policy does not let this process call BlueZ.</summary>
    public const string AccessDenied = "org.freedesktop.DBus.Error.AccessDenied";

    /// <summary>No process owns the bus name of BlueZ: <c>bluetoothd</c> is not running.</summary>
    public const string ServiceUnknown = "org.freedesktop.DBus.Error.ServiceUnknown";

    /// <summary>No process owns the bus name of BlueZ.</summary>
    public const string NameHasNoOwner = "org.freedesktop.DBus.Error.NameHasNoOwner";

    /// <summary>The object, such as a device that BlueZ has forgotten, does not exist.</summary>
    public const string UnknownObject = "org.freedesktop.DBus.Error.UnknownObject";

    /// <summary>The adapter is not ready, which BlueZ reports while it is switched off.</summary>
    public const string NotReady = "org.bluez.Error.NotReady";

    /// <summary>BlueZ refused the operation for lack of authorization.</summary>
    public const string NotAuthorized = "org.bluez.Error.NotAuthorized";

    /// <summary>The object does not exist.</summary>
    public const string DoesNotExist = "org.bluez.Error.DoesNotExist";

    /// <summary>The device is already connected, which older BlueZ versions report as an error.</summary>
    public const string AlreadyConnected = "org.bluez.Error.AlreadyConnected";

    /// <summary>Converts an error from the bus. An <see cref="AcaiaException"/> is kept as it is.</summary>
    /// <param name="error">The error.</param>
    /// <returns>The error to report.</returns>
    public static AcaiaException Translate(Exception error) => error switch
    {
        AcaiaException acaia => acaia,
        DBusErrorReplyException reply => FromReply(reply),
        // The bus cannot be reached, or it closed: Bluetooth cannot be used through it.
        DBusConnectionException => IsAccessDenied(error)
            ? new AcaiaException(BluetoothIssue.Unauthorized, error)
            : new AcaiaException(BluetoothIssue.Unsupported, error),
        UnauthorizedAccessException => new AcaiaException(BluetoothIssue.Unauthorized, error),
        _ => new AcaiaException(AcaiaErrorKind.ConnectionFailed, error),
    };

    /// <summary>Whether an error is the error reply with a given name.</summary>
    public static bool IsReply(Exception error, string name) => error is DBusErrorReplyException reply && reply.ErrorName == name;

    /// <summary>Converts an error reply of a method call.</summary>
    private static AcaiaException FromReply(DBusErrorReplyException reply) => reply.ErrorName switch
    {
        AccessDenied or NotAuthorized => new AcaiaException(BluetoothIssue.Unauthorized, reply),
        ServiceUnknown or NameHasNoOwner => new AcaiaException(BluetoothIssue.Unsupported, reply),
        NotReady => new AcaiaException(BluetoothIssue.PoweredOff, reply),
        UnknownObject or DoesNotExist => new AcaiaException(AcaiaErrorKind.ScaleNotFound, reply),
        _ => new AcaiaException(AcaiaErrorKind.ConnectionFailed, reply),
    };

    /// <summary>Whether the operating system refused access to the socket of the bus.</summary>
    private static bool IsAccessDenied(Exception error)
    {
        for (var inner = error.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is UnauthorizedAccessException or SocketException { SocketErrorCode: SocketError.AccessDenied })
            {
                return true;
            }
        }
        return false;
    }
}
#endif
