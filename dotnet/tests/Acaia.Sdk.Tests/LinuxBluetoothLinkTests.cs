// The BlueZ transport runs here against a fake bus, which works on any operating system.
#pragma warning disable CA1416

using Acaia.Sdk.Transport;
using Tmds.DBus.Protocol;
using static Acaia.Sdk.Tests.BlueZFixtures;
using static Acaia.Sdk.Tests.LinuxBluetoothScanTests;

namespace Acaia.Sdk.Tests;

public sealed class LinuxBluetoothLinkTests
{
    private const ulong Address = 0x0C0000000001;
    private static readonly string DeviceAt = DevicePath(Address);
    private static readonly string NotifyAt = DeviceAt + "/service0010/char0011";
    private static readonly string WriteAt = DeviceAt + "/service0010/char0014";

    /// <summary>A bus that knows the scale and its services, and resolves them when it connects.</summary>
    private static FakeBlueZBus Scale(int service = 1, params string[] writeFlags)
    {
        var bus = new FakeBlueZBus([AdapterObject(), Device(Address, "ACAIAM-O1"), .. Gatt(DeviceAt, BluetoothProfile.Services[service], writeFlags.Length == 0 ? ["write-without-response"] : writeFlags)])
        {
            OnConnect = Resolve,
        };
        return bus;
    }

    /// <summary>Reports the device as connected and its services as resolved.</summary>
    private static void Resolve(FakeBlueZBus bus, string device) =>
        _ = Task.Run(() => bus.Change(device, BlueZNames.Device, ("Connected", VariantValue.Bool(true)), ("ServicesResolved", VariantValue.Bool(true))));

    private static Task<IScaleLink> Connect(FakeBlueZBus bus) => BlueZTransport(bus).ConnectAsync(Address, CancellationToken.None);

    [Fact]
    public async Task OpeningConnectsResolvesTheServicesAndStartsTheNotifications()
    {
        var bus = Scale();
        var link = await Connect(bus);
        Assert.Contains($"Connect {DeviceAt}", bus.Calls);
        Assert.Equal($"StartNotify {NotifyAt}", bus.Calls[^1]);

        bus.Change(NotifyAt, BlueZNames.GattCharacteristic, ("Value", VariantValue.Array(new byte[] { 0xEF, 0xDD, 0x0C })));
        Assert.Equal(new byte[] { 0xEF, 0xDD, 0x0C }, await link.Incoming.ReadAsync());

        await link.WriteAsync([0xEF, 0xDD, 0x00], CancellationToken.None);
        var write = Assert.Single(bus.Writes);
        Assert.Equal(WriteAt, write.Path);
        Assert.Equal(new byte[] { 0xEF, 0xDD, 0x00 }, write.Value);
        Assert.Equal("command", write.Type);
        await link.CloseAsync();
    }

    /// <summary>The service with one characteristic for both directions writes to the characteristic it notifies on.</summary>
    [Fact]
    public async Task TheSharedCharacteristicCarriesBothDirections()
    {
        var bus = Scale(service: 0);
        var link = await Connect(bus);
        await link.WriteAsync([1], CancellationToken.None);
        Assert.Equal(NotifyAt, Assert.Single(bus.Writes).Path);
        await link.CloseAsync();
    }

    [Fact]
    public async Task ACharacteristicWithoutWriteWithoutResponseIsWrittenWithResponse()
    {
        var bus = Scale(1, "write");
        var link = await Connect(bus);
        await link.WriteAsync([1], CancellationToken.None);
        Assert.Equal("request", Assert.Single(bus.Writes).Type);
        await link.CloseAsync();
    }

    /// <summary>A device that is already connected, with its services resolved, opens without waiting.</summary>
    [Fact]
    public async Task AnAlreadyConnectedDeviceOpensAtOnce()
    {
        var bus = Scale();
        bus.OnConnect = null;
        bus.Failures["Connect"] = new DBusErrorReplyException(BlueZErrors.AlreadyConnected, "Already Connected");
        bus.Change(DeviceAt, BlueZNames.Device, ("Connected", VariantValue.Bool(true)), ("ServicesResolved", VariantValue.Bool(true)));
        var link = await Connect(bus);
        Assert.Equal($"StartNotify {NotifyAt}", bus.Calls[^1]);
        await link.CloseAsync();
    }

    [Fact]
    public async Task AnUnknownScaleIsNotFound()
    {
        var bus = Scale();
        var error = await Assert.ThrowsAsync<AcaiaException>(() => BlueZTransport(bus).ConnectAsync(Address + 1, CancellationToken.None));
        Assert.Equal(AcaiaErrorKind.ScaleNotFound, error.Kind);
        Assert.True(bus.IsDisposed);
    }

    /// <summary>A device without the service is refused, and disconnected, without a second attempt.</summary>
    [Fact]
    public async Task ADeviceWithoutTheServiceIsRefusedAndDisconnected()
    {
        var bus = new FakeBlueZBus(AdapterObject(), Device(Address, "ACAIAM-O1")) { OnConnect = Resolve };
        var error = await Assert.ThrowsAsync<AcaiaException>(() => Connect(bus));
        Assert.Equal(AcaiaErrorKind.ServiceNotFound, error.Kind);
        Assert.Single(bus.Calls, call => call == $"Connect {DeviceAt}");
        Assert.Contains($"Disconnect {DeviceAt}", bus.Calls);
        Assert.True(bus.IsDisposed);
    }

    /// <summary>A connection that is not made in time is tried again; each attempt is closed.</summary>
    [Fact]
    public async Task AConnectionThatIsNotMadeIsTriedAgainAndTimesOut()
    {
        // The limit of the whole connection is long, so that a busy machine still has time for both attempts.
        var attempts = FastAttempts with { Timeout = TimeSpan.FromSeconds(30) };
        var buses = await TimedOutAttempts(bus => bus.Stalls.Add("Connect"), attempts);
        Assert.Equal(2, buses.Count);
    }

    /// <summary>Once connected, only the overall timeout limits the wait for the services.</summary>
    [Fact]
    public async Task ServicesThatAreNeverResolvedTimeOut()
    {
        var buses = await TimedOutAttempts(bus => bus.OnConnect = null, FastAttempts);
        Assert.Single(buses);
    }

    /// <summary>A transport that opens a new bus that knows the scale for each attempt, as the real one does.</summary>
    private static LinuxBluetoothTransport FreshBuses(List<FakeBlueZBus> buses, Action<FakeBlueZBus> configure, ConnectionAttemptPolicy? attempts = null) =>
        BlueZTransport(
            _ =>
            {
                var bus = Scale();
                lock (buses)
                {
                    configure(bus);
                    buses.Add(bus);
                }
                return Task.FromResult<IBlueZBus>(bus);
            },
            attempts);

    /// <summary>Connects with attempts that each time out, and returns their buses, each closed.</summary>
    private static async Task<List<FakeBlueZBus>> TimedOutAttempts(Action<FakeBlueZBus> configure, ConnectionAttemptPolicy attempts)
    {
        var buses = new List<FakeBlueZBus>();
        var transport = FreshBuses(buses, configure, attempts);
        var error = await Assert.ThrowsAsync<AcaiaException>(() => transport.ConnectAsync(Address, CancellationToken.None));
        Assert.Equal(AcaiaErrorKind.ConnectionTimedOut, error.Kind);
        Assert.All(buses, bus => Assert.True(bus.IsDisposed));
        Assert.All(buses, bus => Assert.Contains($"Disconnect {DeviceAt}", bus.Calls));
        return buses;
    }

    [Fact]
    public async Task ADeviceThatDisconnectsWhileOpeningFails()
    {
        var buses = new List<FakeBlueZBus>();
        var transport = FreshBuses(buses, bus =>
            bus.OnConnect = (fake, device) => _ = Task.Run(() => fake.Change(device, BlueZNames.Device, ("Connected", VariantValue.Bool(false)))));
        var error = await Assert.ThrowsAsync<AcaiaException>(() => transport.ConnectAsync(Address, CancellationToken.None));
        Assert.Equal(AcaiaErrorKind.ConnectionFailed, error.Kind);
        Assert.Equal(2, buses.Count);
    }

    [Theory]
    [InlineData("org.freedesktop.DBus.Error.AccessDenied", AcaiaErrorKind.BluetoothUnavailable)]
    [InlineData("org.bluez.Error.Failed", AcaiaErrorKind.ConnectionFailed)]
    public async Task AConnectionThatBlueZRefusesFails(string errorName, AcaiaErrorKind kind)
    {
        var buses = new List<FakeBlueZBus>();
        var transport = FreshBuses(buses, bus => bus.Failures["Connect"] = new DBusErrorReplyException(errorName, "refused"));
        var error = await Assert.ThrowsAsync<AcaiaException>(() => transport.ConnectAsync(Address, CancellationToken.None));
        Assert.Equal(kind, error.Kind);
        Assert.All(buses, bus => Assert.True(bus.IsDisposed));
    }

    [Fact]
    public async Task ConnectingWithTheAdapterOffFailsAsPoweredOff()
    {
        var bus = new FakeBlueZBus(AdapterObject(powered: false), Device(Address, "ACAIAM-O1"));
        var error = await Assert.ThrowsAsync<AcaiaException>(() => Connect(bus));
        Assert.Equal(BluetoothIssue.PoweredOff, error.Issue);
    }

    /// <summary>A link that drops ends its notifications, so that the session reports the loss.</summary>
    [Fact]
    public async Task ALinkThatDropsEndsItsNotifications()
    {
        var bus = Scale();
        var link = await Connect(bus);
        bus.Change(DeviceAt, BlueZNames.Device, ("Connected", VariantValue.Bool(false)), ("ServicesResolved", VariantValue.Bool(false)));
        Assert.True(await Async.Eventually(() => link.Incoming.Completion.IsCompleted));
        await link.CloseAsync();
    }

    [Fact]
    public async Task ALinkEndsWhenItsBusCloses()
    {
        var bus = Scale();
        var link = await Connect(bus);
        bus.Drop(new IOException("connection reset"));
        Assert.True(await Async.Eventually(() => link.Incoming.Completion.IsCompleted));
        await link.CloseAsync();
    }

    [Fact]
    public async Task ALinkEndsWhenBlueZLeavesTheBus()
    {
        var bus = Scale();
        var link = await Connect(bus);
        bus.LoseService();
        Assert.True(await Async.Eventually(() => link.Incoming.Completion.IsCompleted));
        await link.CloseAsync();
    }

    [Fact]
    public async Task ALinkEndsWhenTheDeviceIsRemoved()
    {
        var bus = Scale();
        var link = await Connect(bus);
        bus.Remove(DeviceAt + "/service0010");
        await Task.Delay(50);
        Assert.False(link.Incoming.Completion.IsCompleted);
        bus.Remove(DeviceAt);
        Assert.True(await Async.Eventually(() => link.Incoming.Completion.IsCompleted));
        await link.CloseAsync();
    }

    [Fact]
    public async Task ClosingDisconnectsOnceAndRefusesLaterWrites()
    {
        var bus = Scale();
        var link = await Connect(bus);
        await link.CloseAsync();
        await link.CloseAsync();
        Assert.Single(bus.Calls, call => call == $"Disconnect {DeviceAt}");
        Assert.True(bus.IsDisposed);
        Assert.True(link.Incoming.Completion.IsCompleted);
        var error = await Assert.ThrowsAsync<AcaiaException>(() => link.WriteAsync([1], CancellationToken.None));
        Assert.Equal(AcaiaErrorKind.NotConnected, error.Kind);
    }

    /// <summary>A disconnection that BlueZ does not answer does not keep the link from closing.</summary>
    [Fact]
    public async Task ClosingFinishesWhenTheDisconnectionFails()
    {
        var bus = Scale();
        var link = await Connect(bus);
        bus.Failures["Disconnect"] = new DBusErrorReplyException("org.bluez.Error.NotConnected", "Not Connected");
        await link.CloseAsync();
        Assert.True(bus.IsDisposed);
        Assert.True(link.Incoming.Completion.IsCompleted);
    }

    /// <summary>BlueZ answers a disconnection about two seconds later; closing does not wait for the answer.</summary>
    [Fact]
    public async Task ClosingReturnsBeforeBlueZHasDisconnected()
    {
        var bus = Scale();
        var release = new TaskCompletionSource();
        bus.Holds["Disconnect"] = release.Task;
        var link = await Connect(bus);

        var closing = link.CloseAsync();
        Assert.True(closing.IsCompletedSuccessfully);
        Assert.True(link.Incoming.Completion.IsCompleted);
        Assert.Equal(0, bus.SubscriptionCount);
        Assert.Contains($"Disconnect {DeviceAt}", bus.Calls);
        Assert.False(bus.IsDisposed);

        release.SetResult();
        Assert.True(await Async.Eventually(() => bus.IsDisposed));
    }

    /// <summary>A link to a scale that is still disconnecting waits for the disconnection before it connects.</summary>
    [Fact]
    public async Task ReopeningWaitsForThePendingDisconnection()
    {
        var release = new TaskCompletionSource();
        var buses = new List<FakeBlueZBus>();
        var slow = new ConnectionAttemptPolicy(Attempts: 2, AttemptTimeout: TimeSpan.FromSeconds(3), RetryDelay: TimeSpan.FromMilliseconds(10), Timeout: TimeSpan.FromSeconds(5));
        var transport = FreshBuses(buses, bus => bus.Holds["Disconnect"] = buses.Count == 0 ? release.Task : Task.CompletedTask, slow);
        var first = await transport.ConnectAsync(Address, CancellationToken.None);
        await first.CloseAsync();

        var reopening = transport.ConnectAsync(Address, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(reopening.IsCompleted);
        Assert.Single(buses);

        release.SetResult();
        var second = await reopening;
        Assert.Equal(2, buses.Count);
        Assert.True(buses[0].IsDisposed);
        Assert.Contains($"Connect {DeviceAt}", buses[1].Calls);
        await second.CloseAsync();
    }

    /// <summary>Waiting for a disconnection that BlueZ does not answer stays within the overall time limit.</summary>
    [Fact]
    public async Task APendingDisconnectionKeepsTheOverallTimeout()
    {
        var buses = new List<FakeBlueZBus>();
        var never = new TaskCompletionSource().Task;
        var policy = new ConnectionAttemptPolicy(Attempts: 2, AttemptTimeout: TimeSpan.FromSeconds(0.6), RetryDelay: TimeSpan.FromMilliseconds(10), Timeout: TimeSpan.FromSeconds(1));
        var transport = FreshBuses(
            buses,
            bus =>
            {
                bus.Stalls.Add("Connect");
                bus.Holds["Disconnect"] = never;
            },
            policy);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<AcaiaException>(() => transport.ConnectAsync(Address, CancellationToken.None));
        Assert.Equal(AcaiaErrorKind.ConnectionTimedOut, error.Kind);
        // Not before the limit of 1 second, and not long after it. The upper bound leaves room for a busy
        // machine: without the limit, the wait would not end at all.
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(5));
        Assert.Single(buses);
    }

    [Fact]
    public async Task AWriteThatBlueZRefusesLosesTheConnection()
    {
        var bus = Scale();
        var link = await Connect(bus);
        bus.Failures["WriteValue"] = new DBusErrorReplyException("org.bluez.Error.Failed", "Not connected");
        var error = await Assert.ThrowsAsync<AcaiaException>(() => link.WriteAsync([1], CancellationToken.None));
        Assert.Equal(AcaiaErrorKind.ConnectionLost, error.Kind);
        await link.CloseAsync();
    }
}
