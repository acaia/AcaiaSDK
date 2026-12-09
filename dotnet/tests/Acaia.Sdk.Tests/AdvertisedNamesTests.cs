using Acaia.Sdk.Protocol;
using Acaia.Sdk.Transport;

namespace Acaia.Sdk.Tests;

public sealed class AdvertisedNamesTests
{
    private readonly AdvertisedNames names = new(name => ScaleModels.FromAdvertisedName(name) is not null);

    /// <summary>A name seen in a scan response is reported for later advertisements without a name.</summary>
    [Fact]
    public void ANameIsKeptForAdvertisementsWithoutOne()
    {
        Assert.Null(names.Resolve(1, null));
        Assert.Equal("ACAIAM-O1234", names.Resolve(1, "ACAIAM-O1234"));
        Assert.Equal("ACAIAM-O1234", names.Resolve(1, null));
        Assert.Equal("ACAIAM-O1234", names.Resolve(1, ""));
    }

    [Fact]
    public void UnsupportedNamesAreNotKept()
    {
        Assert.Null(names.Resolve(2, "Headphones"));
        Assert.Null(names.Resolve(2, null));
        Assert.Equal(0, names.Count);
    }

    /// <summary>An address that advertises an unsupported name loses the name it had.</summary>
    [Fact]
    public void AnUnsupportedNameRemovesTheAddress()
    {
        names.Resolve(3, "PEARLS-1234");
        Assert.Null(names.Resolve(3, "Headphones"));
        Assert.Null(names.Resolve(3, null));
        Assert.Equal(0, names.Count);
    }

    /// <summary>The table never holds more than its capacity: it starts again empty when full.</summary>
    [Fact]
    public void TheTableIsCapped()
    {
        for (ulong address = 0; address < AdvertisedNames.Capacity; address++)
        {
            names.Resolve(address, "ACAIAM-O" + address);
        }
        Assert.Equal(AdvertisedNames.Capacity, names.Count);
        Assert.Equal("ACAIAM-O0", names.Resolve(0, "ACAIAM-O0"));
        Assert.Equal(AdvertisedNames.Capacity, names.Count);
        Assert.Equal("ACAIAM-O NEW", names.Resolve(10_000, "ACAIAM-O NEW"));
        Assert.Equal(1, names.Count);
        Assert.Null(names.Resolve(1, null));
        Assert.Equal("ACAIAM-O NEW", names.Resolve(10_000, null));
    }
}
