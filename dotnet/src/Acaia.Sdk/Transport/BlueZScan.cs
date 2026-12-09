#if !WINDOWS
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Tmds.DBus.Protocol;

namespace Acaia.Sdk.Transport;

/// <summary>
/// The state of one BlueZ scan: the discoveries for the consumer, and the signals of BlueZ that
/// end the scan.
/// </summary>
/// <remarks>
/// The scan subscribes to the signals before it reads the objects BlueZ already knows, so that a
/// device added in between is not missed. Signals that arrive before the objects have been read
/// wait in order, and are handled once the adapter is known. A device can then be reported twice,
/// which is harmless: a scan may report a scale more than once.
/// </remarks>
internal sealed class BlueZScan : IDisposable
{
    /// <summary>The most discoveries a scan keeps for a consumer that reads slowly.</summary>
    private const int DiscoveryBufferSize = 64;

    private readonly ILogger log;
    private readonly Lock gate = new();
    private readonly List<Action<BlueZDiscoveries>> early = [];
    private readonly List<IDisposable> subscriptions = [];
    private BlueZDiscoveries? discoveries;
    private string? adapter;
    private volatile bool discovering;
    private volatile bool stopping;

    /// <summary>Creates the state of a scan on a connection.</summary>
    /// <param name="bus">The connection of the scan.</param>
    /// <param name="log">Receives the reason when the scan ends by itself.</param>
    public BlueZScan(IBlueZBus bus, ILogger log)
    {
        Bus = bus;
        this.log = log;
        Found = Channel.CreateBounded<TransportDiscovery>(new BoundedChannelOptions(DiscoveryBufferSize)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
    }

    /// <summary>The connection of the scan.</summary>
    public IBlueZBus Bus { get; }

    /// <summary>The discoveries for the consumer. The channel fails when the scan ends by itself.</summary>
    public Channel<TransportDiscovery> Found { get; }

    /// <summary>The path of the adapter that scans, once it is known.</summary>
    public string? Adapter => Read(() => adapter);

    /// <summary>Keeps a signal subscription, to end it when the scan stops.</summary>
    public void Keep(IDisposable subscription)
    {
        lock (gate)
        {
            subscriptions.Add(subscription);
        }
    }

    /// <summary>Handles the signals that waited, and reports the devices BlueZ already knew.</summary>
    /// <param name="scanning">The adapter that scans.</param>
    /// <param name="table">The table of the discoveries of the scan.</param>
    /// <param name="known">The objects BlueZ exported when the scan started.</param>
    public void Begin(string scanning, BlueZDiscoveries table, IEnumerable<BlueZObject> known)
    {
        lock (gate)
        {
            adapter = scanning;
            discoveries = table;
            foreach (var item in known)
            {
                Offer(table.Added(item));
            }
            early.ForEach(handle => handle(table));
            early.Clear();
        }
    }

    /// <summary>Records that BlueZ started the discovery, after which its end, unasked, ends the scan.</summary>
    public void DiscoveryStarted() => discovering = true;

    /// <summary>Handles an <c>InterfacesAdded</c> signal.</summary>
    public void OnAdded(BlueZObject item) => Handle(table => Offer(table.Added(item)));

    /// <summary>Handles an <c>InterfacesRemoved</c> signal: the removal of the adapter ends the scan.</summary>
    public void OnRemoved(BlueZRemoval removal) => Handle(_ =>
    {
        if (removal.Path == adapter && removal.Interfaces.Contains(BlueZNames.Adapter))
        {
            End(BluetoothIssue.Unsupported, "the Bluetooth adapter was removed during the scan");
        }
    });

    /// <summary>Handles a <c>PropertiesChanged</c> signal.</summary>
    public void OnChanged(BlueZPropertiesChange change) => Handle(table =>
    {
        if (change.Path == adapter && change.Interface == BlueZNames.Adapter)
        {
            OnAdapterChanged(change.Changed);
            return;
        }
        Offer(table.Changed(change));
    });

    /// <summary>Ends the scan when BlueZ leaves the bus.</summary>
    public void OnServiceLost() => End(BluetoothIssue.Unsupported, "BlueZ left the system bus during the scan");

    /// <summary>Ends the scan when its connection to the bus ends without being asked to.</summary>
    public void OnBusClosed(Task<Exception?> closing)
    {
        var reason = closing.IsFaulted ? closing.Exception : closing.Result;
        End(BluetoothIssue.Unsupported, "the connection to the system bus ended during the scan", reason);
    }

    /// <summary>Marks the scan as stopped by its consumer, and ends the subscriptions.</summary>
    public void Stop()
    {
        stopping = true;
        List<IDisposable> ending;
        lock (gate)
        {
            ending = [.. subscriptions];
            subscriptions.Clear();
        }
        ending.ForEach(subscription => subscription.Dispose());
    }

    /// <summary>Ends the subscriptions and closes the connection.</summary>
    public void Dispose()
    {
        Stop();
        Bus.Dispose();
    }

    /// <summary>Ends the scan when the adapter is switched off or its discovery stops unasked.</summary>
    private void OnAdapterChanged(IReadOnlyDictionary<string, VariantValue> changed)
    {
        if (BlueZProperties.Bool(changed, "Powered") == false)
        {
            End(BluetoothIssue.PoweredOff, "Bluetooth was switched off during the scan");
        }
        else if (discovering && BlueZProperties.Bool(changed, "Discovering") == false)
        {
            // BlueZ keeps the discovery of a client on until the client stops it or leaves, so the
            // adapter stopped for another reason, such as a reset.
            End(BluetoothIssue.Unsupported, "the Bluetooth adapter stopped discovering during the scan");
        }
    }

    /// <summary>Handles a signal now when the adapter is known, or later, in order, when it is not yet.</summary>
    private void Handle(Action<BlueZDiscoveries> handle)
    {
        lock (gate)
        {
            if (discoveries is null)
            {
                early.Add(handle);
                return;
            }
            handle(discoveries);
        }
    }

    /// <summary>Fails the discoveries of the consumer, unless the consumer stopped the scan.</summary>
    private void End(BluetoothIssue issue, string reason, Exception? cause = null)
    {
        if (stopping)
        {
            return;
        }
        if (Found.Writer.TryComplete(new AcaiaException(issue, cause)))
        {
            log.LogError(cause, "the Bluetooth scan ended: {Reason}", reason);
        }
    }

    /// <summary>Passes a discovery to the consumer.</summary>
    private void Offer(TransportDiscovery? discovery)
    {
        if (discovery is not null)
        {
            Found.Writer.TryWrite(discovery);
        }
    }

    /// <summary>Reads a field under the lock.</summary>
    private T Read<T>(Func<T> read)
    {
        lock (gate)
        {
            return read();
        }
    }
}
#endif
