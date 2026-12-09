// The BlueZ transport runs here against a fake bus, which works on any operating system.
#pragma warning disable CA1416

using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using Tmds.DBus.Protocol;
using static Acaia.Sdk.Tests.BlueZFixtures;

namespace Acaia.Sdk.Tests;

public sealed class LinuxBluetoothScanTests
{
    private const ulong Known = 0x0A0000000001;
    private const ulong Added = 0x0A0000000002;

    /// <summary>
    /// The attempts of a test that expects an attempt to run out of time: short, so that the test ends quickly.
    /// A test that expects a connection must not use them, because a busy machine can need longer.
    /// </summary>
    internal static ConnectionAttemptPolicy FastAttempts { get; } =
        new(Attempts: 2, AttemptTimeout: TimeSpan.FromSeconds(0.3), RetryDelay: TimeSpan.FromMilliseconds(10), Timeout: TimeSpan.FromSeconds(1));

    /// <summary>
    /// The attempts of every other test: long enough for a busy machine. A fake bus answers at once,
    /// so a test waits this long only when it fails.
    /// </summary>
    internal static ConnectionAttemptPolicy PatientAttempts { get; } =
        new(Attempts: 2, AttemptTimeout: TimeSpan.FromSeconds(10), RetryDelay: TimeSpan.FromMilliseconds(10), Timeout: TimeSpan.FromSeconds(30));

    /// <summary>A transport whose every connection to the bus is the given one.</summary>
    internal static LinuxBluetoothTransport BlueZTransport(IBlueZBus bus) => BlueZTransport(_ => Task.FromResult(bus));

    /// <summary>A transport that opens its connections to the bus with a function.</summary>
    internal static LinuxBluetoothTransport BlueZTransport(Func<CancellationToken, Task<IBlueZBus>> openBus, ConnectionAttemptPolicy? attempts = null) =>
        new(openBus, name => name.StartsWith("ACAIAM-O", StringComparison.Ordinal), NullLogger.Instance, attempts ?? PatientAttempts, TimeProvider.System);

    [Fact]
    public async Task AScanReportsKnownDevicesThenNewOnesThenSignalChanges()
    {
        var bus = new FakeBlueZBus(AdapterObject(), Device(Known, "ACAIAM-O KNOWN"), Device(0x0B, "Headphones", -40));
        await using var scan = BlueZTransport(bus).ScanAsync(CancellationToken.None).GetAsyncEnumerator();

        Assert.True(await scan.MoveNextAsync());
        Assert.Equal(new TransportDiscovery(Known, "ACAIAM-O KNOWN", null), scan.Current);
        Assert.True(await Async.Eventually(() => bus.Calls.Contains($"StartDiscovery {Adapter}")));

        bus.Add(Device(Added, "ACAIAM-O ADDED", -70));
        Assert.True(await scan.MoveNextAsync());
        Assert.Equal(new TransportDiscovery(Added, "ACAIAM-O ADDED", -70), scan.Current);

        bus.Change(DevicePath(Known), BlueZNames.Device, ("RSSI", VariantValue.Int16(-55)));
        Assert.True(await scan.MoveNextAsync());
        Assert.Equal(new TransportDiscovery(Known, "ACAIAM-O KNOWN", -55), scan.Current);
    }

    [Fact]
    public async Task AScanAsksForLowEnergyWithoutDuplicateDetection()
    {
        var bus = new FakeBlueZBus(AdapterObject(), Device(Known, "ACAIAM-O KNOWN"));
        await Async.FirstAsync(BlueZTransport(bus).ScanAsync(CancellationToken.None));
        Assert.Equal(["GetManagedObjects /", $"SetDiscoveryFilter {Adapter}", $"StartDiscovery {Adapter}", $"StopDiscovery {Adapter}"], bus.Calls);
        Assert.Equal("le", bus.Filter!["Transport"].GetString());
        Assert.True(bus.Filter["DuplicateData"].GetBool());
    }

    /// <summary>A scan that its consumer leaves, or cancels, stops the discovery and closes its connection.</summary>
    [Fact]
    public async Task EndingTheScanStopsTheDiscoveryAndClosesTheBus()
    {
        var left = new FakeBlueZBus(AdapterObject(), Device(Known, "ACAIAM-O KNOWN"));
        await Async.FirstAsync(BlueZTransport(left).ScanAsync(CancellationToken.None));
        Assert.True(left.IsDisposed);
        Assert.Equal(0, left.SubscriptionCount);

        var cancelled = new FakeBlueZBus(AdapterObject());
        using var cancellation = new CancellationTokenSource();
        var reading = Async.Collect(BlueZTransport(cancelled).ScanAsync(cancellation.Token));
        Assert.True(await Async.Eventually(() => cancelled.Calls.Contains($"StartDiscovery {Adapter}")));
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        Assert.Contains($"StopDiscovery {Adapter}", cancelled.Calls);
        Assert.True(cancelled.IsDisposed);
    }

    /// <summary>A failure to stop the discovery is logged; closing the connection stops it anyway.</summary>
    [Fact]
    public async Task AFailureToStopTheDiscoveryStillClosesTheBus()
    {
        var bus = new FakeBlueZBus(AdapterObject(), Device(Known, "ACAIAM-O KNOWN"));
        bus.Failures["StopDiscovery"] = new DBusErrorReplyException("org.bluez.Error.Failed", "No discovery started");
        await Async.FirstAsync(BlueZTransport(bus).ScanAsync(CancellationToken.None));
        Assert.True(bus.IsDisposed);
    }

    [Fact]
    public async Task AScanWithoutAnAdapterFailsAsUnsupported()
    {
        var bus = new FakeBlueZBus(Device(Known, "ACAIAM-O KNOWN"));
        await AssertScanFails(bus, BluetoothIssue.Unsupported);
        Assert.True(bus.IsDisposed);
    }

    [Fact]
    public async Task AScanWithTheAdapterOffFailsAsPoweredOff() =>
        await AssertScanFails(new FakeBlueZBus(AdapterObject(powered: false)), BluetoothIssue.PoweredOff);

    [Theory]
    [InlineData("org.bluez.Error.NotReady", BluetoothIssue.PoweredOff)]
    [InlineData("org.freedesktop.DBus.Error.AccessDenied", BluetoothIssue.Unauthorized)]
    [InlineData("org.freedesktop.DBus.Error.ServiceUnknown", BluetoothIssue.Unsupported)]
    public async Task AScanThatBlueZRefusesFails(string errorName, BluetoothIssue issue)
    {
        var bus = new FakeBlueZBus(AdapterObject());
        bus.Failures["StartDiscovery"] = new DBusErrorReplyException(errorName, "refused");
        await AssertScanFails(bus, issue);
        Assert.True(bus.IsDisposed);
    }

    [Fact]
    public async Task AScanWithoutTheSystemBusFailsAsUnsupported()
    {
        var transport = BlueZTransport(_ => Task.FromException<IBlueZBus>(new DBusConnectFailedException("No such file or directory")));
        var error = await Assert.ThrowsAsync<AcaiaException>(() => Async.Collect(transport.ScanAsync(CancellationToken.None)));
        Assert.Equal(BluetoothIssue.Unsupported, error.Issue);
    }

    [Fact]
    public async Task AScanEndsWhenTheAdapterIsSwitchedOff()
    {
        var bus = new FakeBlueZBus(AdapterObject());
        var reading = Async.Collect(BlueZTransport(bus).ScanAsync(CancellationToken.None));
        Assert.True(await Async.Eventually(() => bus.Calls.Contains($"StartDiscovery {Adapter}")));
        bus.Change(Adapter, BlueZNames.Adapter, ("Powered", VariantValue.Bool(false)));
        var error = await Assert.ThrowsAsync<AcaiaException>(() => reading);
        Assert.Equal(BluetoothIssue.PoweredOff, error.Issue);
    }

    [Fact]
    public async Task AScanEndsWhenTheBusCloses()
    {
        var bus = new FakeBlueZBus(AdapterObject());
        var reading = Async.Collect(BlueZTransport(bus).ScanAsync(CancellationToken.None));
        Assert.True(await Async.Eventually(() => bus.Calls.Contains($"StartDiscovery {Adapter}")));
        bus.Drop(new IOException("connection reset"));
        var error = await Assert.ThrowsAsync<AcaiaException>(() => reading);
        Assert.Equal(BluetoothIssue.Unsupported, error.Issue);
    }

    /// <summary>The scan subscribes before it reads the known devices, so a device added in between is reported.</summary>
    [Fact]
    public async Task ADeviceAddedWhileTheKnownDevicesAreReadIsReported()
    {
        var bus = new FakeBlueZBus(AdapterObject(), Device(Known, "ACAIAM-O KNOWN"))
        {
            AfterSnapshot = fake =>
            {
                fake.AfterSnapshot = null;
                fake.Add(Device(Added, "ACAIAM-O ADDED", -60));
            },
        };
        await using var scan = BlueZTransport(bus).ScanAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await scan.MoveNextAsync());
        Assert.Equal(Known, scan.Current.Id);
        Assert.True(await scan.MoveNextAsync());
        Assert.Equal(new TransportDiscovery(Added, "ACAIAM-O ADDED", -60), scan.Current);
    }

    /// <summary>A device both in the known objects and in a signal is reported twice, which is harmless.</summary>
    [Fact]
    public async Task ADeviceSeenTwiceWhileTheScanStartsIsReportedTwice()
    {
        var device = Device(Known, "ACAIAM-O KNOWN", -50);
        var bus = new FakeBlueZBus(AdapterObject(), device)
        {
            AfterSnapshot = fake =>
            {
                fake.AfterSnapshot = null;
                fake.Change(device.Path, BlueZNames.Device, ("RSSI", VariantValue.Int16(-50)));
            },
        };
        await using var scan = BlueZTransport(bus).ScanAsync(CancellationToken.None).GetAsyncEnumerator();
        var expected = new TransportDiscovery(Known, "ACAIAM-O KNOWN", -50);
        Assert.True(await scan.MoveNextAsync());
        Assert.Equal(expected, scan.Current);
        Assert.True(await scan.MoveNextAsync());
        Assert.Equal(expected, scan.Current);
    }

    [Fact]
    public async Task AScanEndsWhenTheAdapterIsRemoved()
    {
        var bus = new FakeBlueZBus(AdapterObject(), AdapterObject(path: "/org/bluez/hci1"));
        var reading = await StartedScan(bus);
        bus.Remove("/org/bluez/hci1");
        await Task.Delay(50);
        Assert.False(reading.IsCompleted);
        bus.Remove(Adapter);
        var error = await Assert.ThrowsAsync<AcaiaException>(() => reading);
        Assert.Equal(BluetoothIssue.Unsupported, error.Issue);
        Assert.True(bus.IsDisposed);
    }

    [Fact]
    public async Task AScanEndsWhenBlueZLeavesTheBus()
    {
        var bus = new FakeBlueZBus(AdapterObject());
        var reading = await StartedScan(bus);
        bus.LoseService();
        var error = await Assert.ThrowsAsync<AcaiaException>(() => reading);
        Assert.Equal(BluetoothIssue.Unsupported, error.Issue);
    }

    [Fact]
    public async Task AScanEndsWhenTheDiscoveryStopsUnasked()
    {
        var bus = new FakeBlueZBus(AdapterObject());
        var reading = await StartedScan(bus);
        bus.Change(Adapter, BlueZNames.Adapter, ("Discovering", VariantValue.Bool(false)));
        var error = await Assert.ThrowsAsync<AcaiaException>(() => reading);
        Assert.Equal(BluetoothIssue.Unsupported, error.Issue);
    }

    /// <summary>A discovery of another client that ends before this scan starts its own does not end the scan.</summary>
    [Fact]
    public async Task AnEndOfDiscoveryBeforeTheScanStartsIsIgnored()
    {
        var bus = new FakeBlueZBus(AdapterObject())
        {
            AfterSnapshot = fake =>
            {
                fake.AfterSnapshot = null;
                fake.Change(Adapter, BlueZNames.Adapter, ("Discovering", VariantValue.Bool(false)));
            },
        };
        await using var scan = BlueZTransport(bus).ScanAsync(CancellationToken.None).GetAsyncEnumerator();
        var next = scan.MoveNextAsync();
        Assert.True(await Async.Eventually(() => bus.Calls.Contains($"StartDiscovery {Adapter}")));
        bus.Add(Device(Added, "ACAIAM-O ADDED"));
        Assert.True(await next);
        Assert.Equal(Added, scan.Current.Id);
    }

    /// <summary>Starts collecting a scan, and returns once its discovery has started.</summary>
    private static async Task<Task<List<TransportDiscovery>>> StartedScan(FakeBlueZBus bus)
    {
        var reading = Async.Collect(BlueZTransport(bus).ScanAsync(CancellationToken.None));
        Assert.True(await Async.Eventually(() => bus.Calls.Contains($"StartDiscovery {Adapter}")));
        return reading;
    }

    private static async Task AssertScanFails(FakeBlueZBus bus, BluetoothIssue issue)
    {
        var error = await Assert.ThrowsAsync<AcaiaException>(() => Async.Collect(BlueZTransport(bus).ScanAsync(CancellationToken.None)));
        Assert.Equal(AcaiaErrorKind.BluetoothUnavailable, error.Kind);
        Assert.Equal(issue, error.Issue);
    }
}
