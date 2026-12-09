namespace Acaia.Sdk.Support;

/// <summary>The categories of the SDK's log messages, for filtering in the application's logging configuration.</summary>
internal static class LogCategories
{
    /// <summary>Scanning and connecting.</summary>
    public const string Central = "Acaia.Sdk.Central";

    /// <summary>One connection to a scale.</summary>
    public const string Session = "Acaia.Sdk.Session";

    /// <summary>The Bluetooth transport.</summary>
    public const string Bluetooth = "Acaia.Sdk.Bluetooth";

    /// <summary>The simulated scale.</summary>
    public const string Simulator = "Acaia.Sdk.Simulator";
}
