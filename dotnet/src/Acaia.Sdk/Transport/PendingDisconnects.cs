#if !WINDOWS
using Microsoft.Extensions.Logging;

namespace Acaia.Sdk.Transport;

/// <summary>
/// The disconnections that closed links have asked BlueZ for and that BlueZ has not finished yet,
/// by Bluetooth address.
/// </summary>
/// <remarks>
/// BlueZ answers <c>Device1.Disconnect</c> only once the device is disconnected, about two seconds
/// later. A link closes without waiting for that answer, and a new link to the same scale waits
/// for it instead: connecting while BlueZ still disconnects would end the new link as soon as the
/// disconnection completes.
/// </remarks>
internal sealed class PendingDisconnects(ILogger log)
{
    private readonly Lock gate = new();
    private readonly Dictionary<ulong, Task> pending = [];

    /// <summary>Records a disconnection until it finishes.</summary>
    /// <param name="address">The Bluetooth address of the device.</param>
    /// <param name="disconnecting">Finishes when the disconnection has finished or was given up. It must not fail.</param>
    public void Add(ulong address, Task disconnecting)
    {
        if (disconnecting.IsCompleted)
        {
            return;
        }
        Task combined;
        lock (gate)
        {
            combined = pending.TryGetValue(address, out var earlier) ? Task.WhenAll(earlier, disconnecting) : disconnecting;
            pending[address] = combined;
        }
        _ = combined.ContinueWith(
            _ => Remove(address, combined),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Waits until the disconnections of a device have finished.</summary>
    /// <param name="address">The Bluetooth address of the device.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    public async Task WaitAsync(ulong address, CancellationToken cancellationToken)
    {
        Task? disconnecting;
        lock (gate)
        {
            disconnecting = pending.GetValueOrDefault(address);
        }
        if (disconnecting is null)
        {
            return;
        }
        log.LogInformation("waiting for {Address:X12} to finish disconnecting", address);
        await disconnecting.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Forgets a disconnection that finished, unless a later one replaced it.</summary>
    private void Remove(ulong address, Task finished)
    {
        lock (gate)
        {
            if (pending.GetValueOrDefault(address) == finished)
            {
                pending.Remove(address);
            }
        }
    }
}
#endif
