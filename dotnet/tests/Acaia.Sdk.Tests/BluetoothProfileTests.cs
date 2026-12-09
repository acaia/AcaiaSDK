using Acaia.Sdk.Transport;

namespace Acaia.Sdk.Tests;

public sealed class BluetoothProfileTests
{
    /// <summary>A service no scale offers.</summary>
    private static readonly Guid Unknown = BluetoothProfile.Uuid("180F");

    [Fact]
    public void ShortUuidsAreExpanded() =>
        Assert.Equal(Guid.Parse("00002A80-0000-1000-8000-00805F9B34FB"), BluetoothProfile.Uuid("2A80"));

    /// <summary>The services, and their order, are those of the table in section 2.2.</summary>
    [Fact]
    public void ServicesFollowTheProtocolTable()
    {
        ScaleService[] expected =
        [
            ScaleService.Of("1820", "2A80", "2A80"),
            ScaleService.Of(
                "49535343-FE7D-4AE5-8FA9-9FAFD205E455",
                "49535343-1E4D-4BD9-BA61-23C647249616",
                "49535343-8841-43F4-A8D4-ECBE34729BB3"),
            ScaleService.Of(
                "0000FE40-CC7A-482A-984A-7F2ED5B3E58F",
                "0000FE42-8E22-4541-9D4C-21EDAE82ED19",
                "0000FE41-8E22-4541-9D4C-21EDAE82ED19"),
        ];
        Assert.Equal(expected, BluetoothProfile.Services);
        Assert.Equal([true, false, false], BluetoothProfile.Services.Select(service => service.SharesCharacteristic));
    }

    [Fact]
    public void TheServiceIsChosenByWhatTheScaleOffers()
    {
        foreach (var service in BluetoothProfile.Services)
        {
            Assert.Equal(service, BluetoothProfile.Service([Unknown, service.Service]));
        }
    }

    /// <summary>A device that offers more than one service of the table uses the first one in the table.</summary>
    [Fact]
    public void TheFirstOfferedServiceOfTheTableIsChosen()
    {
        var services = BluetoothProfile.Services;
        Assert.Equal(services[0], BluetoothProfile.Service([services[2].Service, services[0].Service]));
        Assert.Equal(services[1], BluetoothProfile.Service([services[2].Service, services[1].Service]));
    }

    [Fact]
    public void ADeviceWithoutAKnownServiceHasNoMatch()
    {
        Assert.Null(BluetoothProfile.Service([Unknown]));
        Assert.Null(BluetoothProfile.Service([]));
    }

    [Fact]
    public void LimitsMatch()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), BluetoothProfile.ConnectTimeout);
    }

    [Fact]
    public void AllAttemptsFitInTheConnectTimeout()
    {
        var policy = BluetoothProfile.ConnectAttempts;
        Assert.Equal(2, policy.Attempts);
        Assert.Equal(BluetoothProfile.ConnectTimeout, policy.Timeout);
        Assert.True(policy.Budget <= policy.Timeout);
    }
}
