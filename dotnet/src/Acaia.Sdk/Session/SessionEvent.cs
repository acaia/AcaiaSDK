using Acaia.Sdk.Protocol;

namespace Acaia.Sdk.Session;

/// <summary>Something a session reports to its owner.</summary>
internal abstract record SessionEvent
{
    private SessionEvent()
    {
    }

    /// <summary>The connection sequence is complete and the scale is sending data.</summary>
    public sealed record Ready : SessionEvent;

    /// <summary>The scale reported a weight.</summary>
    /// <param name="Reading">The weight.</param>
    public sealed record WeightReported(WeightReading Reading) : SessionEvent;

    /// <summary>The scale reported its timer.</summary>
    /// <param name="Reading">The timer.</param>
    public sealed record TimerReported(TimerReading Reading) : SessionEvent;

    /// <summary>The scale reported its battery level.</summary>
    /// <param name="Percent">The level.</param>
    public sealed record BatteryReported(byte Percent) : SessionEvent;

    /// <summary>The scale sent a status message.</summary>
    /// <param name="Reading">The status.</param>
    public sealed record StatusReported(StatusReading Reading) : SessionEvent;

    /// <summary>A frame was received and rejected.</summary>
    /// <param name="Failure">Why.</param>
    public sealed record FrameRejected(FrameFailure Failure) : SessionEvent;

    /// <summary>No valid frame arrived within the liveness timeout. The session is over.</summary>
    public sealed record Lost : SessionEvent;
}

/// <summary>Something the owner of a session must do.</summary>
internal abstract record SessionEffect
{
    private SessionEffect()
    {
    }

    /// <summary>Write this command to the scale.</summary>
    /// <param name="Command">The command.</param>
    public sealed record Send(Command Command) : SessionEffect;

    /// <summary>Report this event.</summary>
    /// <param name="Event">The event.</param>
    public sealed record Report(SessionEvent Event) : SessionEffect;
}
