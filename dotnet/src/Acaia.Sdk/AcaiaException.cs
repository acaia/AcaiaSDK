namespace Acaia.Sdk;

/// <summary>Why Bluetooth cannot be used.</summary>
public enum BluetoothIssue
{
    /// <summary>Bluetooth is switched off.</summary>
    PoweredOff,

    /// <summary>The application is not allowed to use Bluetooth.</summary>
    Unauthorized,

    /// <summary>The device does not support Bluetooth Low Energy.</summary>
    Unsupported,
}

/// <summary>The kinds of error the SDK reports.</summary>
public enum AcaiaErrorKind
{
    /// <summary>Bluetooth cannot be used. <see cref="AcaiaException.Issue"/> says why.</summary>
    BluetoothUnavailable,

    /// <summary>The scale is not known. Connect to a scale that the current scan reported.</summary>
    ScaleNotFound,

    /// <summary>The connection could not be established.</summary>
    ConnectionFailed,

    /// <summary>The scale did not accept the connection in time.</summary>
    ConnectionTimedOut,

    /// <summary>The device does not offer the service this SDK uses.</summary>
    ServiceNotFound,

    /// <summary>The link dropped, or the scale stopped sending data.</summary>
    ConnectionLost,

    /// <summary>The scale is no longer connected.</summary>
    NotConnected,
}

/// <summary>An error reported by the SDK. Its message is a short description in English.</summary>
public sealed class AcaiaException : Exception
{
    /// <summary>Creates an error of a kind other than <see cref="AcaiaErrorKind.BluetoothUnavailable"/>.</summary>
    /// <param name="kind">The kind of error.</param>
    /// <param name="innerException">The error that caused this one, if any.</param>
    /// <exception cref="ArgumentException">When <paramref name="kind"/> is <see cref="AcaiaErrorKind.BluetoothUnavailable"/>, which needs an issue.</exception>
    public AcaiaException(AcaiaErrorKind kind, Exception? innerException = null)
        : base(Describe(kind, null), innerException)
    {
        if (kind == AcaiaErrorKind.BluetoothUnavailable)
        {
            throw new ArgumentException("A Bluetooth error needs an issue.", nameof(kind));
        }
        Kind = kind;
    }

    /// <summary>Creates an error that says that Bluetooth cannot be used.</summary>
    /// <param name="issue">Why Bluetooth cannot be used.</param>
    /// <param name="innerException">The error that caused this one, if any.</param>
    public AcaiaException(BluetoothIssue issue, Exception? innerException = null)
        : base(Describe(AcaiaErrorKind.BluetoothUnavailable, issue), innerException)
    {
        Kind = AcaiaErrorKind.BluetoothUnavailable;
        Issue = issue;
    }

    /// <summary>The kind of error.</summary>
    public AcaiaErrorKind Kind { get; }

    /// <summary>Why Bluetooth cannot be used, when <see cref="Kind"/> is <see cref="AcaiaErrorKind.BluetoothUnavailable"/>.</summary>
    public BluetoothIssue? Issue { get; }

    /// <summary>The message for a kind of error.</summary>
    private static string Describe(AcaiaErrorKind kind, BluetoothIssue? issue) => (kind, issue) switch
    {
        (AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.PoweredOff) => "Bluetooth is switched off.",
        (AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.Unauthorized) => "This app is not allowed to use Bluetooth.",
        (AcaiaErrorKind.BluetoothUnavailable, _) => "This device does not support Bluetooth Low Energy.",
        (AcaiaErrorKind.ScaleNotFound, _) => "The scale was not found. Scan again.",
        (AcaiaErrorKind.ConnectionFailed, _) => "The connection could not be established.",
        (AcaiaErrorKind.ConnectionTimedOut, _) => "The scale did not respond in time.",
        (AcaiaErrorKind.ServiceNotFound, _) => "The device is not a supported scale.",
        (AcaiaErrorKind.ConnectionLost, _) => "The connection to the scale was lost.",
        _ => "The scale is not connected.",
    };
}
