#if !WINDOWS
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace Acaia.Sdk.Transport;

/// <summary>
/// The Bluetooth transport of an operating system that the target does not support: every scan
/// and every connection fails with <see cref="BluetoothIssue.Unsupported"/>.
/// </summary>
internal sealed class UnsupportedBluetoothTransport : IScaleTransport
{
    private readonly ILogger log;

    /// <summary>Creates the transport.</summary>
    /// <param name="log">Receives a message for each refused operation.</param>
    public UnsupportedBluetoothTransport(ILogger log) => this.log = log;

    /// <inheritdoc/>
    public async IAsyncEnumerable<TransportDiscovery> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Awaiting the failed task throws its error, before the first element.
        await Task.FromException(Refuse("scan")).ConfigureAwait(false);
        yield break;
    }

    /// <inheritdoc/>
    public Task<IScaleLink> ConnectAsync(ulong id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromException<IScaleLink>(Refuse("connection"));
    }

    /// <summary>Logs and returns the error of a refused operation.</summary>
    private AcaiaException Refuse(string operation)
    {
        log.LogError("Bluetooth {Operation} refused: this build of the SDK supports Bluetooth on Linux only, use the Windows target on Windows", operation);
        return new AcaiaException(BluetoothIssue.Unsupported);
    }
}
#endif
