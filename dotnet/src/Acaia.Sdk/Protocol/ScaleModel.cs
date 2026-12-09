using System.Text;

namespace Acaia.Sdk.Protocol;

/// <summary>A scale model the SDK supports. See section 7 of the Acaia Open Protocol.</summary>
internal enum ScaleModel
{
    /// <summary>Cinco.</summary>
    Cinco,

    /// <summary>Cosmo.</summary>
    Cosmo,

    /// <summary>Lunar.</summary>
    Lunar,

    /// <summary>Onyx.</summary>
    Onyx,

    /// <summary>A scale of the same family as Umbra whose name does not give its model.</summary>
    Other,

    /// <summary>Pearl.</summary>
    Pearl,

    /// <summary>A Pearl or a Lunar. The name does not say which.</summary>
    PearlOrLunar,

    /// <summary>Pearl S.</summary>
    PearlS,

    /// <summary>Pyxis.</summary>
    Pyxis,

    /// <summary>Pyxis2.</summary>
    Pyxis2,

    /// <summary>Umbra and Umbra Duo.</summary>
    Umbra,
}

/// <summary>The length in bytes of the timer item, which depends on the scale model.</summary>
internal enum TimerItemLength
{
    /// <summary>Minutes, seconds, and tenths.</summary>
    WithoutState = 3,

    /// <summary>Minutes, seconds, tenths, and the timer state.</summary>
    WithState = 4,
}

/// <summary>What the SDK knows about each scale model.</summary>
internal static class ScaleModels
{
    /// <summary>The index of the unit byte in the status message of most models.</summary>
    private const int StandardStatusUnitIndex = 2;

    /// <summary>The index of the unit byte in the status message of Cosmo, Pyxis2, and Umbra.</summary>
    private const int UmbraFamilyStatusUnitIndex = 4;

    /// <summary>The difference between an ASCII lowercase letter and its uppercase form.</summary>
    private const byte AsciiCaseOffset = 0x20;

    /// <summary>
    /// The name prefix of the scales that get the heartbeat command: the original Pearl, and a Lunar
    /// that advertises the same prefix.
    /// </summary>
    private const string HeartbeatNamePrefix = "PROCHBT";

    /// <summary>Every model, in the order of the enumeration.</summary>
    public static IReadOnlyList<ScaleModel> All { get; } = Enum.GetValues<ScaleModel>();

    /// <summary>The name of a model in the shared test vectors, for example <c>pearl_or_lunar</c>.</summary>
    /// <param name="model">The model.</param>
    /// <returns>The name in lowercase.</returns>
    public static string RawValue(this ScaleModel model) => model switch
    {
        ScaleModel.PearlOrLunar => "pearl_or_lunar",
        ScaleModel.PearlS => "pearl_s",
        ScaleModel.Pyxis2 => "pyxis_2",
        _ => model.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// The prefixes of the Bluetooth names this model advertises, in uppercase. Some prefixes begin
    /// with another one: <c>PEARLS</c> with <c>PEARL</c>, and <c>ACAIAS-P</c> with <c>ACAIAS</c>. The
    /// longest matching prefix identifies the model.
    /// </summary>
    /// <param name="model">The model.</param>
    /// <returns>The prefixes.</returns>
    public static IReadOnlyList<string> NamePrefixes(this ScaleModel model) => model switch
    {
        ScaleModel.Cinco => ["CINCO"],
        ScaleModel.Cosmo => ["COSMO"],
        ScaleModel.Lunar => ["LUNAR-", "ACAIAL"],
        ScaleModel.Onyx => ["ACAIAM-O"],
        ScaleModel.Other => ["ACAIAS"],
        ScaleModel.Pearl => ["PEARL", "ACAIAP"],
        ScaleModel.PearlOrLunar => ["INFOS", "PROCHBT"],
        ScaleModel.PearlS => ["PEARLS"],
        ScaleModel.Pyxis => ["PYXIS"],
        ScaleModel.Pyxis2 => ["ACAIAS-P"],
        _ => ["UMBRA"],
    };

    /// <summary>The length of the timer item this model sends.</summary>
    /// <param name="model">The model.</param>
    /// <returns>With a state byte on Onyx, without one on every other model.</returns>
    public static TimerItemLength TimerItemLength(this ScaleModel model) =>
        model == ScaleModel.Onyx ? Protocol.TimerItemLength.WithState : Protocol.TimerItemLength.WithoutState;

    /// <summary>
    /// Whether this model sends a timer message when its timer changes on the scale itself. See
    /// section 6.8 of the Acaia Open Protocol.
    /// </summary>
    /// <param name="model">The model.</param>
    /// <returns><see langword="true"/> for Pyxis2.</returns>
    public static bool SendsTimerMessages(this ScaleModel model) => model == ScaleModel.Pyxis2;

    /// <summary>
    /// Whether a model has a timer. Umbra and Umbra Duo have none and must not receive timer
    /// commands. A scale whose name does not give its model is treated as Umbra. See sections 5.5
    /// and 7 of the Acaia Open Protocol.
    /// </summary>
    public static bool HasTimer(this ScaleModel model) => model != ScaleModel.Umbra && model != ScaleModel.Other;

    /// <summary>
    /// Whether the decimal places of a weight come from the unit in the status message instead of
    /// the weight item. See section 6.7 of the Acaia Open Protocol.
    /// </summary>
    /// <param name="model">The model.</param>
    /// <returns><see langword="true"/> for Cinco and Pyxis.</returns>
    public static bool ReadsDecimalPlacesFromStatus(this ScaleModel model) =>
        model is ScaleModel.Cinco or ScaleModel.Pyxis;

    /// <summary>
    /// The index of the byte of the status message that holds the unit. See section 6.5 of the
    /// Acaia Open Protocol.
    /// </summary>
    /// <param name="model">The model.</param>
    /// <returns>The index, or <see langword="null"/> when the model does not report the unit there.</returns>
    public static int? StatusUnitIndex(this ScaleModel model) => model switch
    {
        ScaleModel.Onyx => null,
        ScaleModel.Cosmo or ScaleModel.Other or ScaleModel.Pyxis2 or ScaleModel.Umbra => UmbraFamilyStatusUnitIndex,
        _ => StandardStatusUnitIndex,
    };

    /// <summary>
    /// Identifies a model from an advertised Bluetooth name. The name must begin with one of the
    /// model's prefixes. The case of ASCII letters is ignored, and the name is not trimmed. When
    /// more than one prefix matches, the longest one wins.
    /// </summary>
    /// <param name="advertisedName">The local name from the scale's advertisement.</param>
    /// <returns>The model, or <see langword="null"/> when the name is not one of a supported scale.</returns>
    public static ScaleModel? FromAdvertisedName(string advertisedName) => Match(advertisedName)?.Model;

    /// <summary>
    /// Whether a scale gets the heartbeat command. See section 5.1 of the Acaia Open Protocol.
    /// </summary>
    /// <remarks>
    /// Only the original Pearl needs it. A Lunar can advertise the same prefix and gets it too,
    /// because the name does not tell the two apart. The name decides, not the model: the prefix
    /// identifies the same model as a prefix whose scales get no heartbeat.
    /// </remarks>
    /// <param name="advertisedName">The local name from the scale's advertisement.</param>
    /// <returns>
    /// <see langword="true"/> when the name is that of a supported scale and begins with <c>PROCHBT</c>.
    /// </returns>
    public static bool NeedsHeartbeat(string advertisedName) =>
        Match(advertisedName)?.Prefix == HeartbeatNamePrefix;

    /// <summary>Finds the longest prefix that begins a name, and its model.</summary>
    /// <param name="advertisedName">The local name from the scale's advertisement.</param>
    /// <returns>The model and the prefix, or <see langword="null"/> when no prefix matches.</returns>
    private static (ScaleModel Model, string Prefix)? Match(string advertisedName)
    {
        var name = Encoding.UTF8.GetBytes(advertisedName).Select(AsciiUppercased).ToArray();
        (ScaleModel Model, string Prefix)? match = null;
        var matchLength = 0;
        foreach (var model in All)
        {
            foreach (var prefix in model.NamePrefixes())
            {
                var bytes = Encoding.UTF8.GetBytes(prefix);
                if (bytes.Length > matchLength && name.AsSpan().StartsWith(bytes))
                {
                    match = (model, prefix);
                    matchLength = bytes.Length;
                }
            }
        }
        return match;
    }

    /// <summary>
    /// Converts an ASCII lowercase letter to uppercase and returns every other byte unchanged.
    /// Comparing bytes keeps the match independent of culture and of how Unicode groups characters.
    /// </summary>
    private static byte AsciiUppercased(byte value) =>
        value is >= (byte)'a' and <= (byte)'z' ? (byte)(value - AsciiCaseOffset) : value;
}
