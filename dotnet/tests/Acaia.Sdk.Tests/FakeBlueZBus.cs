using Acaia.Sdk.Transport;
using Tmds.DBus.Protocol;

namespace Acaia.Sdk.Tests;

/// <summary>Builds the objects BlueZ exports, as the D-Bus wrapper reports them.</summary>
internal static class BlueZFixtures
{
    /// <summary>The path of the adapter the fixtures use.</summary>
    public const string Adapter = "/org/bluez/hci0";

    /// <summary>The UUID of a characteristic that is not part of the protocol.</summary>
    public const string OtherUuid = "00002a00-0000-1000-8000-00805f9b34fb";

    /// <summary>An adapter.</summary>
    public static BlueZObject AdapterObject(bool powered = true, string path = Adapter) =>
        Object(path, BlueZNames.Adapter, ("Powered", VariantValue.Bool(powered)), ("Address", VariantValue.String("00:11:22:33:44:55")));

    /// <summary>The path of a device below the adapter.</summary>
    public static string DevicePath(ulong address, string adapter = Adapter) => $"{adapter}/dev_{Format(address, '_')}";

    /// <summary>A device, with a name and a signal strength when given.</summary>
    public static BlueZObject Device(ulong address, string? name, short? rssi = null, string adapter = Adapter)
    {
        var properties = new List<(string, VariantValue)>
        {
            ("Address", VariantValue.String(Format(address, ':'))),
            ("Connected", VariantValue.Bool(false)),
            ("ServicesResolved", VariantValue.Bool(false)),
        };
        if (name is not null)
        {
            properties.Add(("Name", VariantValue.String(name)));
            properties.Add(("Alias", VariantValue.String(name)));
        }
        if (rssi is { } value)
        {
            properties.Add(("RSSI", VariantValue.Int16(value)));
        }
        return Object(DevicePath(address, adapter), BlueZNames.Device, [.. properties]);
    }

    /// <summary>A GATT service of a device.</summary>
    public static BlueZObject Service(string device, int handle, string uuid) =>
        Object($"{device}/service{handle:x4}", BlueZNames.GattService, ("UUID", VariantValue.String(uuid)), ("Primary", VariantValue.Bool(true)));

    /// <summary>A GATT characteristic of a service.</summary>
    public static BlueZObject Characteristic(string service, int handle, string uuid, params string[] flags) =>
        Object($"{service}/char{handle:x4}", BlueZNames.GattCharacteristic, ("UUID", VariantValue.String(uuid)), ("Flags", VariantValue.Array(flags)));

    /// <summary>The service and characteristics of one entry of the table of services, on a device.</summary>
    public static IReadOnlyList<BlueZObject> Gatt(string device, ScaleService service, params string[] writeFlags)
    {
        var serviceObject = Service(device, 0x10, service.Service.ToString());
        var notifyFlags = service.SharesCharacteristic ? ["notify", .. writeFlags] : new[] { "notify" };
        var notify = Characteristic(serviceObject.Path, 0x11, service.Notify.ToString(), notifyFlags);
        return service.SharesCharacteristic
            ? [serviceObject, notify]
            : [serviceObject, notify, Characteristic(serviceObject.Path, 0x14, service.Write.ToString(), writeFlags)];
    }

    /// <summary>An object with one interface.</summary>
    public static BlueZObject Object(string path, string @interface, params (string Name, VariantValue Value)[] properties) =>
        new(path, new Dictionary<string, IReadOnlyDictionary<string, VariantValue>> { [@interface] = Properties(properties) });

    /// <summary>A dictionary of properties.</summary>
    public static IReadOnlyDictionary<string, VariantValue> Properties(params (string Name, VariantValue Value)[] properties) =>
        properties.ToDictionary(property => property.Name, property => property.Value);

    /// <summary>Formats an address with a separator between its bytes.</summary>
    private static string Format(ulong address, char separator) =>
        string.Join(separator, Enumerable.Range(0, 6).Select(index => ((address >> (8 * (5 - index))) & 0xFF).ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
}

/// <summary>A bus that a test controls: it holds the objects of BlueZ, records the calls, and raises the signals.</summary>
internal sealed class FakeBlueZBus : IBlueZBus
{
    private readonly Lock gate = new();
    private readonly List<BlueZObject> objects;
    private readonly List<string> calls = [];
    private readonly List<(string Path, byte[] Value, string Type)> writes = [];
    private readonly List<Action<BlueZObject>> addedHandlers = [];
    private readonly List<Action<BlueZRemoval>> removedHandlers = [];
    private readonly List<Action> lostHandlers = [];
    private readonly List<(string Namespace, Action<BlueZPropertiesChange> Handler)> changeHandlers = [];
    private readonly TaskCompletionSource<Exception?> closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Creates a bus with the given objects.</summary>
    public FakeBlueZBus(params IEnumerable<BlueZObject> objects) => this.objects = [.. objects];

    /// <summary>Errors that calls fail with, by method name.</summary>
    public Dictionary<string, Exception> Failures { get; } = [];

    /// <summary>Calls that never finish, by method name.</summary>
    public HashSet<string> Stalls { get; } = [];

    /// <summary>Calls that wait for a task before they run, by method name.</summary>
    public Dictionary<string, Task> Holds { get; } = [];

    /// <summary>Runs after <c>GetManagedObjects</c> took its snapshot and before it returns.</summary>
    public Action<FakeBlueZBus>? AfterSnapshot { get; set; }

    /// <summary>Runs when <c>Connect</c> is called, for example to resolve the services.</summary>
    public Action<FakeBlueZBus, string>? OnConnect { get; set; }

    /// <summary>The filter of the last <c>SetDiscoveryFilter</c>.</summary>
    public IReadOnlyDictionary<string, VariantValue>? Filter { get; private set; }

    /// <summary>Whether the bus was disposed.</summary>
    public bool IsDisposed => closed.Task.IsCompleted;

    /// <summary>The method calls, as <c>Member path</c>, in order.</summary>
    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (gate)
            {
                return [.. calls];
            }
        }
    }

    /// <summary>The writes, in order.</summary>
    public IReadOnlyList<(string Path, byte[] Value, string Type)> Writes
    {
        get
        {
            lock (gate)
            {
                return [.. writes];
            }
        }
    }

    /// <summary>The number of signal subscriptions that have not ended.</summary>
    public int SubscriptionCount
    {
        get
        {
            lock (gate)
            {
                return addedHandlers.Count + removedHandlers.Count + lostHandlers.Count + changeHandlers.Count;
            }
        }
    }

    /// <inheritdoc/>
    public Task<Exception?> Closed => closed.Task;

    /// <summary>Adds an object and raises <c>InterfacesAdded</c>.</summary>
    public void Add(BlueZObject item)
    {
        List<Action<BlueZObject>> handlers;
        lock (gate)
        {
            objects.Add(item);
            handlers = [.. addedHandlers];
        }
        handlers.ForEach(handler => handler(item));
    }

    /// <summary>Removes an object and raises <c>InterfacesRemoved</c> with its interfaces.</summary>
    public void Remove(string path)
    {
        List<Action<BlueZRemoval>> handlers;
        BlueZRemoval removal;
        lock (gate)
        {
            var removed = objects.Find(item => item.Path == path);
            objects.RemoveAll(item => item.Path == path);
            removal = new BlueZRemoval(path, removed is null ? [] : [.. removed.Interfaces.Keys]);
            handlers = [.. removedHandlers];
        }
        handlers.ForEach(handler => handler(removal));
    }

    /// <summary>Reports that BlueZ left the bus.</summary>
    public void LoseService()
    {
        List<Action> handlers;
        lock (gate)
        {
            handlers = [.. lostHandlers];
        }
        handlers.ForEach(handler => handler());
    }

    /// <summary>Changes properties of an object and raises <c>PropertiesChanged</c>.</summary>
    public void Change(string path, string @interface, params (string Name, VariantValue Value)[] properties)
    {
        var change = new BlueZPropertiesChange(path, @interface, BlueZFixtures.Properties(properties));
        List<Action<BlueZPropertiesChange>> handlers;
        lock (gate)
        {
            var index = objects.FindIndex(item => item.Path == path);
            if (index >= 0 && objects[index].Interface(@interface) is { } current)
            {
                var merged = current.ToDictionary();
                foreach (var (name, value) in properties)
                {
                    merged[name] = value;
                }
                var interfaces = objects[index].Interfaces.ToDictionary();
                interfaces[@interface] = merged;
                objects[index] = objects[index] with { Interfaces = interfaces };
            }
            handlers = [.. changeHandlers.Where(entry => BlueZProperties.IsAtOrBelow(path, entry.Namespace)).Select(entry => entry.Handler)];
        }
        handlers.ForEach(handler => handler(change));
    }

    /// <summary>Ends the connection from the bus's side.</summary>
    public void Drop(Exception reason) => closed.TrySetResult(reason);

    /// <inheritdoc/>
    public Task<IReadOnlyList<BlueZObject>> GetManagedObjectsAsync() => Call("GetManagedObjects", "/", () =>
    {
        IReadOnlyList<BlueZObject> snapshot;
        lock (gate)
        {
            snapshot = [.. objects];
        }
        AfterSnapshot?.Invoke(this);
        return snapshot;
    });

    /// <inheritdoc/>
    public Task<IDisposable> WatchInterfacesAddedAsync(Action<BlueZObject> handler)
    {
        lock (gate)
        {
            addedHandlers.Add(handler);
        }
        return Task.FromResult<IDisposable>(new Subscription(() => Remove(() => addedHandlers.Remove(handler))));
    }

    /// <inheritdoc/>
    public Task<IDisposable> WatchInterfacesRemovedAsync(Action<BlueZRemoval> handler)
    {
        lock (gate)
        {
            removedHandlers.Add(handler);
        }
        return Task.FromResult<IDisposable>(new Subscription(() => Remove(() => removedHandlers.Remove(handler))));
    }

    /// <inheritdoc/>
    public Task<IDisposable> WatchServiceLostAsync(Action handler)
    {
        lock (gate)
        {
            lostHandlers.Add(handler);
        }
        return Task.FromResult<IDisposable>(new Subscription(() => Remove(() => lostHandlers.Remove(handler))));
    }

    /// <inheritdoc/>
    public Task<IDisposable> WatchPropertiesChangedAsync(string pathNamespace, Action<BlueZPropertiesChange> handler)
    {
        var entry = (pathNamespace, handler);
        lock (gate)
        {
            changeHandlers.Add(entry);
        }
        return Task.FromResult<IDisposable>(new Subscription(() => Remove(() => changeHandlers.Remove(entry))));
    }

    /// <inheritdoc/>
    public Task SetDiscoveryFilterAsync(string adapter, IReadOnlyDictionary<string, VariantValue> filter) =>
        Call("SetDiscoveryFilter", adapter, () => Filter = filter);

    /// <inheritdoc/>
    public Task StartDiscoveryAsync(string adapter) => Call("StartDiscovery", adapter, () => { });

    /// <inheritdoc/>
    public Task StopDiscoveryAsync(string adapter) => Call("StopDiscovery", adapter, () => { });

    /// <inheritdoc/>
    public Task ConnectAsync(string device) => Call("Connect", device, () => OnConnect?.Invoke(this, device));

    /// <inheritdoc/>
    public Task DisconnectAsync(string device) => Call("Disconnect", device, () => { });

    /// <inheritdoc/>
    public Task StartNotifyAsync(string characteristic) => Call("StartNotify", characteristic, () => { });

    /// <inheritdoc/>
    public Task WriteValueAsync(string characteristic, byte[] value, string type) => Call("WriteValue", characteristic, () =>
    {
        lock (gate)
        {
            writes.Add((characteristic, value, type));
        }
    });

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (gate)
        {
            addedHandlers.Clear();
            removedHandlers.Clear();
            lostHandlers.Clear();
            changeHandlers.Clear();
        }
        closed.TrySetResult(null);
    }

    /// <summary>Records a call, and fails, stalls, or runs it.</summary>
    private Task Call(string member, string path, Action run) => Call(member, path, () =>
    {
        run();
        return true;
    });

    /// <summary>Records a call that returns a value, and fails, stalls, holds, or runs it.</summary>
    private Task<T> Call<T>(string member, string path, Func<T> run)
    {
        lock (gate)
        {
            calls.Add($"{member} {path}");
        }
        if (IsDisposed)
        {
            return Task.FromException<T>(new DBusConnectionClosedException("The connection is closed."));
        }
        if (Failures.TryGetValue(member, out var failure))
        {
            return Task.FromException<T>(failure);
        }
        if (Stalls.Contains(member))
        {
            return new TaskCompletionSource<T>().Task;
        }
        return Holds.TryGetValue(member, out var hold) ? AfterAsync(hold, run) : Task.FromResult(run());
    }

    /// <summary>Runs a call once its hold is released.</summary>
    private static async Task<T> AfterAsync<T>(Task hold, Func<T> run)
    {
        await hold;
        return run();
    }

    /// <summary>Removes a handler under the lock.</summary>
    private void Remove(Func<bool> remove)
    {
        lock (gate)
        {
            remove();
        }
    }

    /// <summary>A signal subscription that ends when disposed.</summary>
    private sealed class Subscription(Action end) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose() => end();
    }
}
