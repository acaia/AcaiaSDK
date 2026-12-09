// The BlueZ transport runs here on a private bus with python-dbusmock, which works on Linux and on
// other systems where dbus-daemon and python-dbusmock are installed.
#pragma warning disable CA1416

using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging.Abstractions;

namespace Acaia.Sdk.Tests;

/// <summary>
/// The BlueZ transport and its D-Bus wrapper against the bluez5 template of python-dbusmock: real
/// D-Bus messages, signals, and errors, without a Bluetooth adapter.
/// </summary>
public sealed class MockBlueZTests : IDisposable
{
    private const ulong Scale = 0xAABBCCDDEE01;
    private const ulong Added = 0xAABBCCDDEE02;

    private readonly MockBlueZ? mock;
    private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));

    /// <summary>Starts a mock for each test, unless the tests are skipped.</summary>
    public MockBlueZTests()
    {
        if (MockBlueZ.SkipReason is null)
        {
            mock = MockBlueZ.Start();
        }
    }

    private MockBlueZ Mock => mock ?? throw new InvalidOperationException("The mock did not start.");

    [MockBlueZFact]
    public async Task AScanReportsAKnownScaleAndOneAddedLater()
    {
        await using var scan = Transport().ScanAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        Assert.True(await scan.MoveNextAsync());
        Assert.Equal(Scale, scan.Current.Id);
        Assert.Equal("ACAIAM-O1234", scan.Current.Name);

        Mock.Run("add");
        Assert.True(await scan.MoveNextAsync());
        Assert.Equal(Added, scan.Current.Id);
        Assert.Equal("ACAIAM-O5678", scan.Current.Name);
    }

    [MockBlueZFact]
    public async Task ConnectingWaitsForTheServicesAndStartsTheNotifications()
    {
        var connecting = Transport().ConnectAsync(Scale, timeout.Token);
        Assert.True(await Async.Eventually(() => State()[0] == "True"));
        await Task.Delay(200);
        Assert.False(connecting.IsCompleted);
        Assert.Equal("False", State()[1]);

        Mock.Run("resolve");
        var link = await connecting;
        Assert.Equal("True", State()[1]);
        await link.CloseAsync();
    }

    /// <summary>Each write goes out without response, and its echo arrives in order, also when it repeats the previous one.</summary>
    [MockBlueZFact]
    public async Task WritesGoOutAsCommandsAndNotificationsArriveInOrder()
    {
        var link = await ConnectAsync();
        var frames = Enumerable.Range(0, 60).Select(index => new byte[] { 0xEF, 0xDD, (byte)(index / 3) }).ToList();
        foreach (var frame in frames)
        {
            await link.WriteAsync(frame, timeout.Token);
        }
        foreach (var frame in frames)
        {
            Assert.Equal(frame, await link.Incoming.ReadAsync(timeout.Token));
        }
        Assert.All(State()[2].Split(','), type => Assert.Equal("command", type));
        Assert.Equal(frames.Count, State()[2].Split(',').Length);
        await link.CloseAsync();
    }

    [MockBlueZFact]
    public async Task ARemoteDisconnectionEndsTheNotifications()
    {
        var link = await ConnectAsync();
        Mock.Run("drop");
        await link.Incoming.Completion.WaitAsync(timeout.Token);
        await link.CloseAsync();
    }

    /// <summary>A signal that cannot be read is skipped; the link goes on.</summary>
    [MockBlueZFact]
    public async Task ASignalThatCannotBeReadIsIgnored()
    {
        var link = await ConnectAsync();
        Mock.Run("malformed");
        await link.WriteAsync([0xEF, 0xDD, 0x01], timeout.Token);
        Assert.Equal(new byte[] { 0xEF, 0xDD, 0x01 }, await link.Incoming.ReadAsync(timeout.Token));
        await link.CloseAsync();
    }

    [MockBlueZFact]
    public async Task ClosingDisconnectsTheScale()
    {
        var link = await ConnectAsync();
        await link.CloseAsync();
        Assert.True(link.Incoming.Completion.IsCompleted);
        Assert.True(await Async.Eventually(() => State()[0] == "False"));
    }

    [MockBlueZFact]
    public async Task AScanEndsWhenTheAdapterIsRemoved()
    {
        var error = await ScanUntilFailure(() => Mock.Run("rmadapter"));
        Assert.Equal(BluetoothIssue.Unsupported, error.Issue);
    }

    [MockBlueZFact]
    public async Task AScanEndsWhenBlueZLeavesTheBus()
    {
        var error = await ScanUntilFailure(Mock.StopService);
        Assert.Equal(BluetoothIssue.Unsupported, error.Issue);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        mock?.Dispose();
        timeout.Dispose();
    }

    /// <summary>A transport on the private bus that reports the names of the mock.</summary>
    private LinuxBluetoothTransport Transport() =>
        new(name => name.StartsWith("ACAIAM-O", StringComparison.Ordinal), NullLogger.Instance, Mock.Address);

    /// <summary>Connects to the scale, resolving its services once it is connected.</summary>
    private async Task<IScaleLink> ConnectAsync()
    {
        var connecting = Transport().ConnectAsync(Scale, timeout.Token);
        Assert.True(await Async.Eventually(() => State()[0] == "True"));
        Mock.Run("resolve");
        return await connecting;
    }

    /// <summary>Connected, Notifying, and the write types, of the mock.</summary>
    private IReadOnlyList<string> State()
    {
        var lines = Mock.Run("state");
        return lines.Count == 3 ? lines : [.. lines, string.Empty];
    }

    /// <summary>Starts a scan, waits for the scale, runs an action, and returns the error that ends the scan.</summary>
    private async Task<AcaiaException> ScanUntilFailure(Action action)
    {
        await using var scan = Transport().ScanAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        Assert.True(await scan.MoveNextAsync());
        action();
        return await Assert.ThrowsAsync<AcaiaException>(async () =>
        {
            while (await scan.MoveNextAsync())
            {
            }
        });
    }
}
