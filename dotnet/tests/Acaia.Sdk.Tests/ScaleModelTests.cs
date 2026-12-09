using Acaia.Sdk.Protocol;

namespace Acaia.Sdk.Tests;

/// <summary>One case of <c>protocol/vectors/models.json</c>.</summary>
public sealed record ModelCase(string Name, string? Model, bool Heartbeat, bool Timer);

public sealed class ScaleModelTests
{
    private const string File = "models.json";

    public static TheoryData<string> Cases => Vectors.Names(File);

    public static TheoryData<string> ModelsOtherThanOnyx =>
        [.. ScaleModels.All.Where(model => model != ScaleModel.Onyx).Select(model => model.ToString())];

    [Fact]
    public void VectorFileIsLoaded() => Assert.True(Vectors.Load<ModelCase>(File).Count >= 9);

    /// <summary>Every advertised name identifies the expected model, or none.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesTheSharedVectors(string name)
    {
        var vector = Vectors.Case<ModelCase>(File, name, c => c.Name);
        Assert.Equal(vector.Model, ScaleModels.FromAdvertisedName(vector.Name)?.RawValue());
    }

    /// <summary>Only names that begin with `PROCHBT` call for the heartbeat.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void HeartbeatMatchesTheSharedVectors(string name)
    {
        var vector = Vectors.Case<ModelCase>(File, name, c => c.Name);
        Assert.Equal(vector.Heartbeat, ScaleModels.NeedsHeartbeat(vector.Name));
    }

    /// <summary>Only a scale with a timer gets timer commands. A name that identifies no scale gets none.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void TimerMatchesTheSharedVectors(string name)
    {
        var vector = Vectors.Case<ModelCase>(File, name, c => c.Name);
        Assert.Equal(vector.Timer, ScaleModels.FromAdvertisedName(vector.Name)?.HasTimer() ?? false);
    }

    [Fact]
    public void OnyxTimerItemHasAStateByte() =>
        Assert.Equal(TimerItemLength.WithState, ScaleModel.Onyx.TimerItemLength());

    [Theory]
    [MemberData(nameof(ModelsOtherThanOnyx))]
    public void TimerItemHasNoStateByte(string model) =>
        Assert.Equal(TimerItemLength.WithoutState, Enum.Parse<ScaleModel>(model).TimerItemLength());

    /// <summary>The table holds exactly the models of section 7.</summary>
    [Fact]
    public void SupportsTheModelsOfTheProtocol()
    {
        string[] expected = ["cinco", "cosmo", "lunar", "onyx", "other", "pearl", "pearl_or_lunar", "pearl_s", "pyxis", "pyxis_2", "umbra"];
        Assert.Equal(expected.Order(), ScaleModels.All.Select(model => model.RawValue()).Order());
    }

    [Fact]
    public void CincoAndPyxisReadTheDecimalPlacesFromTheStatusMessage() => Assert.Equal(
        [ScaleModel.Cinco, ScaleModel.Pyxis],
        ScaleModels.All.Where(model => model.ReadsDecimalPlacesFromStatus()));

    [Fact]
    public void OnlyPyxis2SendsTimerMessages() =>
        Assert.Equal([ScaleModel.Pyxis2], ScaleModels.All.Where(model => model.SendsTimerMessages()));

    /// <summary>The status message holds the unit at byte 2, at byte 4, or not at all, by model.</summary>
    [Fact]
    public void PositionOfTheUnitInTheStatusMessage()
    {
        ScaleModel[] atByteFour = [ScaleModel.Cosmo, ScaleModel.Other, ScaleModel.Pyxis2, ScaleModel.Umbra];
        Assert.Null(ScaleModel.Onyx.StatusUnitIndex());
        foreach (var model in ScaleModels.All.Where(model => model != ScaleModel.Onyx))
        {
            Assert.Equal(atByteFour.Contains(model) ? 4 : 2, model.StatusUnitIndex());
        }
    }

    /// <summary>Every model declares non-empty, uppercase name prefixes, and no two models share one.</summary>
    [Fact]
    public void EveryModelHasNamePrefixes()
    {
        var prefixes = ScaleModels.All.SelectMany(model => model.NamePrefixes()).ToList();
        Assert.Equal(prefixes.Count, prefixes.Distinct().Count());
        foreach (var model in ScaleModels.All)
        {
            Assert.NotEmpty(model.NamePrefixes());
            Assert.All(model.NamePrefixes(), prefix => Assert.True(prefix.Length > 0 && prefix == prefix.ToUpperInvariant()));
        }
    }
}
