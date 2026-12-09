using Acaia.Sdk;

namespace Acaia.Example.ConsoleApp;

/// <summary>Suggestions for the user after an error.</summary>
internal static class Hints
{
    /// <summary>A suggestion for an error.</summary>
    /// <param name="error">The error.</param>
    /// <returns>A sentence or two for the user.</returns>
    public static string For(AcaiaException error) => (error.Kind, error.Issue, OperatingSystem.IsLinux()) switch
    {
        (AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.PoweredOff, true) =>
            "Switch the adapter on, for example with: bluetoothctl power on",
        (AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.Unauthorized, true) =>
            "Allow this user to call BlueZ, for example by adding it to the bluetooth group, then log in again.",
        (AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.Unsupported, true) =>
            "Check that bluetoothd is running and that the computer has a Bluetooth adapter. In a container, mount /run/dbus.",
        (AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.Unsupported, false) when !OperatingSystem.IsWindows() =>
            "Bluetooth works on Linux and Windows. Try --simulated.",
        (AcaiaErrorKind.BluetoothUnavailable, _, _) => "Check the Bluetooth settings of the computer.",
        (AcaiaErrorKind.ScaleNotFound, _, _) => "Scan again, and connect while the scale is on and nearby.",
        _ => "Make sure the scale is on, nearby, and not connected to another device, then try again.",
    };
}
