# Acaia.Sdk

The C# SDK for Acaia scales. It connects to a scale over Bluetooth Low Energy and gives your application the weight, tare, the timer, and the battery level.

| Platform | Bluetooth | Target framework |
| --- | --- | --- |
| Windows 10 version 2004 (build 19041) or later | Windows Runtime API | `net10.0-windows10.0.19041.0` or later |
| Linux | BlueZ 5.55 or later, on the system D-Bus | `net10.0` |

A simulated scale works on every operating system that runs .NET 10, so that you can develop without a scale.

## Quick start

```csharp
using Acaia.Sdk;

var central = new AcaiaCentral();

// Find a scale. Leaving the loop ends the scan.
DiscoveredScale? found = null;
await foreach (var discovered in central.ScanAsync(cancellationToken))
{
    found = discovered;
    break;
}

await using var scale = await central.ConnectAsync(found!, cancellationToken: cancellationToken);

// Send commands.
await scale.TareAsync();
await scale.StartTimerAsync();

// Read the weight. The timer, the battery level, and the status have streams of their own.
await foreach (var weight in scale.WeightUpdates(cancellationToken))
{
    Console.WriteLine($"{weight.Value} {weight.Unit} {weight.IsStable}");
}
```

## Documentation

The guide, the example applications, and the protocol specification are in the repository:

- [Guide to the C# SDK](https://github.com/acaia/AcaiaSDK/blob/main/dotnet/README.md): requirements on Windows and Linux, errors, logging, and the simulated scale.
- [Example applications](https://github.com/acaia/AcaiaSDK/tree/main/dotnet/examples): a WPF application for Windows and a console application.
- [Acaia Open Protocol](https://github.com/acaia/AcaiaSDK/blob/main/protocol/acaia-open-protocol.md): the specification that the SDK implements.

## License

Apache License 2.0.
