using System.Threading.Channels;

namespace Acaia.Sdk.Transport;

/// <summary>A device a transport found while scanning.</summary>
/// <param name="Id">The identifier to pass to <see cref="IScaleTransport.ConnectAsync"/>: the Bluetooth address.</param>
/// <param name="Name">The advertised name.</param>
/// <param name="Rssi">The signal strength in dBm, or <see langword="null"/> when it is not known.</param>
internal sealed record TransportDiscovery(ulong Id, string Name, int? Rssi);

/// <summary>
/// Finds scales and opens links to them. The SDK has two transports: Bluetooth, and a simulated one
/// that needs no hardware.
/// </summary>
internal interface IScaleTransport
{
    /// <summary>Scans for devices.</summary>
    /// <param name="cancellationToken">Ends the scan.</param>
    /// <returns>
    /// The discoveries. The scan runs until the consumer stops enumerating. The enumeration fails
    /// with an <see cref="AcaiaException"/> when scanning is not possible.
    /// </returns>
    IAsyncEnumerable<TransportDiscovery> ScanAsync(CancellationToken cancellationToken);

    /// <summary>Opens a link to a device.</summary>
    /// <param name="id">The identifier from the discovery.</param>
    /// <param name="cancellationToken">Ends the attempt.</param>
    /// <returns>A link that is ready to carry frames in both directions.</returns>
    /// <exception cref="AcaiaException">When the link cannot be opened.</exception>
    Task<IScaleLink> ConnectAsync(ulong id, CancellationToken cancellationToken);
}

/// <summary>An open, two-way byte channel to one scale.</summary>
internal interface IScaleLink
{
    /// <summary>
    /// The bytes the scale sends, one element per notification. The channel completes when the link
    /// closes, whichever side closes it.
    /// </summary>
    ChannelReader<byte[]> Incoming { get; }

    /// <summary>Writes one command frame to the scale.</summary>
    /// <param name="bytes">The frame.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>A task that completes when the write is queued.</returns>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.NotConnected"/> when the link is closed.</exception>
    Task WriteAsync(byte[] bytes, CancellationToken cancellationToken);

    /// <summary>Closes the link. Closing a closed link does nothing.</summary>
    /// <returns>A task that completes when the link is closed.</returns>
    Task CloseAsync();
}
