// The D-Bus wrapper runs here on any operating system: it only fails to reach a bus.
#pragma warning disable CA1416

using Acaia.Sdk.Protocol;
using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging.Abstractions;

namespace Acaia.Sdk.Tests;

/// <summary>
/// The Bluetooth central of the target that is not specific to Windows, with a system bus that
/// cannot be reached. On Linux this exercises the BlueZ transport and its D-Bus connection; on
/// other operating systems, the central that refuses Bluetooth. Both fail the same way.
/// </summary>
public sealed class BluetoothCentralTests
{
    /// <summary>A D-Bus address where no bus listens, on any machine.</summary>
    private const string UnreachableBus = "unix:path=/nonexistent/acaia-sdk-tests/system_bus_socket";

    private static AcaiaCentral Central() => new(NullLoggerFactory.Instance, UnreachableBus);

    [Fact]
    public async Task AScanFailsAtOnceWhenTheSystemBusCannotBeReached()
    {
        var error = await Assert.ThrowsAsync<AcaiaException>(() => Async.FirstAsync(Central().ScanAsync()));
        Assert.Equal(AcaiaErrorKind.BluetoothUnavailable, error.Kind);
        Assert.Equal(BluetoothIssue.Unsupported, error.Issue);
    }

    [Fact]
    public async Task ConnectingFailsWhenTheSystemBusCannotBeReached()
    {
        var scale = new DiscoveredScale(1, "ACAIAM-O1234", null, ScaleModel.Onyx);
        var error = await Assert.ThrowsAsync<AcaiaException>(() => Central().ConnectAsync(scale));
        Assert.Equal(AcaiaErrorKind.BluetoothUnavailable, error.Kind);
        Assert.Equal(BluetoothIssue.Unsupported, error.Issue);
    }

    /// <summary>The D-Bus wrapper reports a bus that cannot be reached as Bluetooth that cannot be used.</summary>
    [Fact]
    public async Task TheBusWrapperReportsAnUnreachableBusAsUnsupported()
    {
        var error = await Assert.ThrowsAsync<AcaiaException>(() => DBusBlueZBus.OpenAsync(UnreachableBus, NullLogger.Instance, CancellationToken.None));
        Assert.Equal(AcaiaErrorKind.BluetoothUnavailable, error.Kind);
        Assert.Equal(BluetoothIssue.Unsupported, error.Issue);
    }

    /// <summary>The BlueZ transport, on any operating system, fails cleanly on a bus that cannot be reached.</summary>
    [Fact]
    public async Task TheBlueZTransportFailsCleanlyWithoutABus()
    {
        var transport = new LinuxBluetoothTransport(_ => true, NullLogger.Instance, UnreachableBus);
        var scanning = await Assert.ThrowsAsync<AcaiaException>(() => Async.FirstAsync(transport.ScanAsync(CancellationToken.None)));
        Assert.Equal(BluetoothIssue.Unsupported, scanning.Issue);
        var connecting = await Assert.ThrowsAsync<AcaiaException>(() => transport.ConnectAsync(1, CancellationToken.None));
        Assert.Equal(BluetoothIssue.Unsupported, connecting.Issue);
    }
}
