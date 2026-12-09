using System.Net.Sockets;
using Acaia.Sdk.Transport;
using Tmds.DBus.Protocol;
using static Acaia.Sdk.Tests.BlueZFixtures;

namespace Acaia.Sdk.Tests;

public sealed class BlueZPropertiesTests
{
    [Fact]
    public void AnAddressIsParsedFromItsTextAndFromThePathOfTheDevice()
    {
        Assert.Equal(0xAABBCCDDEEFFUL, BlueZProperties.ParseAddress("AA:BB:CC:DD:EE:FF"));
        Assert.Equal(0x0123456789ABUL, BlueZProperties.ParseAddress("01:23:45:67:89:ab"));
        Assert.Equal(0xAABBCCDDEEFFUL, BlueZProperties.AddressOfPath("/org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF"));
        Assert.Null(BlueZProperties.ParseAddress("AA:BB:CC:DD:EE"));
        Assert.Null(BlueZProperties.ParseAddress("AA:BB:CC:DD:EE:GG"));
        Assert.Null(BlueZProperties.ParseAddress("AAA:B:CC:DD:EE:FF"));
        Assert.Null(BlueZProperties.AddressOfPath("/org/bluez/hci0"));
        Assert.Null(BlueZProperties.AddressOfPath("/org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF/service0010"));
    }

    [Fact]
    public void PropertiesAreReadByTheirType()
    {
        var properties = Properties(
            ("Name", VariantValue.String("PEARLS-1234")),
            ("RSSI", VariantValue.Int16(-61)),
            ("Connected", VariantValue.Bool(true)),
            ("Flags", VariantValue.Array(new[] { "read", "notify" })),
            ("Value", VariantValue.Array(new byte[] { 0xEF, 0xDD, 0x0C })),
            ("Device", VariantValue.ObjectPath("/org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF")));
        Assert.Equal("PEARLS-1234", BlueZProperties.String(properties, "Name"));
        Assert.Equal((short)-61, BlueZProperties.Int16(properties, "RSSI"));
        Assert.True(BlueZProperties.Bool(properties, "Connected"));
        Assert.Equal(["read", "notify"], BlueZProperties.Strings(properties, "Flags"));
        Assert.Equal(new byte[] { 0xEF, 0xDD, 0x0C }, BlueZProperties.Bytes(properties, "Value"));
        Assert.Equal("/org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF", BlueZProperties.ObjectPath(properties, "Device"));
    }

    /// <summary>A property of an unexpected type reads as missing instead of throwing.</summary>
    [Fact]
    public void APropertyOfAnotherTypeReadsAsMissing()
    {
        var properties = Properties(
            ("Name", VariantValue.Int32(7)),
            ("RSSI", VariantValue.Int32(-61)),
            ("Connected", VariantValue.String("yes")),
            ("Flags", VariantValue.Array(new byte[] { 1 })),
            ("Value", VariantValue.Array(new[] { "EF" })));
        Assert.Null(BlueZProperties.String(properties, "Name"));
        Assert.Null(BlueZProperties.Int16(properties, "RSSI"));
        Assert.Null(BlueZProperties.Bool(properties, "Connected"));
        Assert.Null(BlueZProperties.Strings(properties, "Flags"));
        Assert.Null(BlueZProperties.Bytes(properties, "Value"));
        Assert.Null(BlueZProperties.String(properties, "Missing"));
    }

    [Fact]
    public void TheAdvertisedNameIsTheNameOrElseTheAlias()
    {
        Assert.Equal("LUNAR-1", BlueZProperties.AdvertisedName(Properties(("Name", VariantValue.String("LUNAR-1")), ("Alias", VariantValue.String("Kitchen")))));
        Assert.Equal("LUNAR-2", BlueZProperties.AdvertisedName(Properties(("Alias", VariantValue.String("LUNAR-2")))));
        Assert.Null(BlueZProperties.AdvertisedName(Properties(("RSSI", VariantValue.Int16(-50)))));
    }
}

public sealed class BlueZDiscoveriesTests
{
    private const ulong Address = 0x0011223344AA;

    private static BlueZDiscoveries Table() => new(Adapter, name => name.StartsWith("ACAIAM-O", StringComparison.Ordinal));

    private static BlueZPropertiesChange DeviceChange(params (string Name, VariantValue Value)[] properties) =>
        new(DevicePath(Address), BlueZNames.Device, Properties(properties));

    [Fact]
    public void AKnownDeviceWithTheNameOfAScaleIsReported()
    {
        var discovery = Table().Added(Device(Address, "ACAIAM-O1234", -58));
        Assert.Equal(new TransportDiscovery(Address, "ACAIAM-O1234", -58), discovery);
    }

    [Fact]
    public void OtherDevicesAndObjectsAreNotReported()
    {
        var table = Table();
        Assert.Null(table.Added(Device(Address, "Headphones", -40)));
        Assert.Null(table.Added(Device(Address + 1, null, -40)));
        Assert.Null(table.Added(AdapterObject()));
        Assert.Null(table.Added(Device(Address + 2, "ACAIAM-O1234", -40, adapter: "/org/bluez/hci1")));
    }

    /// <summary>BlueZ reports the name once. Later changes of the signal strength are reported under it.</summary>
    [Fact]
    public void ASignalStrengthChangeIsReportedUnderTheRememberedName()
    {
        var table = Table();
        Assert.Null(table.Changed(DeviceChange(("RSSI", VariantValue.Int16(-70)))));
        Assert.NotNull(table.Changed(DeviceChange(("Name", VariantValue.String("ACAIAM-O1234")))));
        Assert.Equal(new TransportDiscovery(Address, "ACAIAM-O1234", -65), table.Changed(DeviceChange(("RSSI", VariantValue.Int16(-65)))));
    }

    /// <summary>BlueZ reports a change for every advertisement. Only the name and the signal strength lead to a report.</summary>
    [Fact]
    public void ChangesOfOtherPropertiesAreNotReported()
    {
        var table = Table();
        Assert.NotNull(table.Added(Device(Address, "ACAIAM-O1234", -58)));
        Assert.Null(table.Changed(DeviceChange(("ManufacturerData", VariantValue.Array(new byte[] { 1, 2 })))));
        Assert.Null(table.Changed(DeviceChange(("Connected", VariantValue.Bool(true)))));
        Assert.Null(table.Changed(new BlueZPropertiesChange(DevicePath(Address) + "/service0010/char0011", BlueZNames.GattCharacteristic, Properties(("Value", VariantValue.Array(new byte[] { 1 }))))));
    }

    [Fact]
    public void ADeviceThatTakesAnotherNameIsNoLongerReported()
    {
        var table = Table();
        Assert.NotNull(table.Added(Device(Address, "ACAIAM-O1234", -58)));
        Assert.Null(table.Changed(DeviceChange(("Name", VariantValue.String("Headphones")))));
        Assert.Null(table.Changed(DeviceChange(("RSSI", VariantValue.Int16(-60)))));
    }
}

public sealed class BlueZObjectsTests
{
    private const ulong Address = 0xC0FFEE000001;
    private static readonly string DeviceAt = DevicePath(Address);

    [Fact]
    public void TheFirstAdapterIsUsedWhenItIsPoweredOn()
    {
        Assert.Equal("/org/bluez/hci0", BlueZObjects.PoweredAdapter([AdapterObject(path: "/org/bluez/hci1"), AdapterObject()]));
        var off = Assert.Throws<AcaiaException>(() => BlueZObjects.PoweredAdapter([AdapterObject(powered: false)]));
        Assert.Equal(BluetoothIssue.PoweredOff, off.Issue);
        var none = Assert.Throws<AcaiaException>(() => BlueZObjects.PoweredAdapter([Device(Address, "ACAIAM-O1")]));
        Assert.Equal(BluetoothIssue.Unsupported, none.Issue);
    }

    [Fact]
    public void ADeviceIsFoundByAddress()
    {
        IReadOnlyList<BlueZObject> objects = [AdapterObject(), Device(Address, "ACAIAM-O1"), Device(Address + 1, "ACAIAM-O2")];
        Assert.Equal(DevicePath(Address + 1), BlueZObjects.Device(objects, Adapter, Address + 1));
        var error = Assert.Throws<AcaiaException>(() => BlueZObjects.Device(objects, Adapter, Address + 2));
        Assert.Equal(AcaiaErrorKind.ScaleNotFound, error.Kind);
    }

    /// <summary>Each service of the table is found, with its characteristics.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void EachServiceOfTheProtocolIsFound(int index)
    {
        var service = BluetoothProfile.Services[index];
        var objects = Gatt(DeviceAt, service, "write-without-response");
        var paths = BlueZObjects.Gatt(objects, DeviceAt);
        Assert.Equal(service, paths.Match);
        Assert.Equal(DeviceAt + "/service0010/char0011", paths.Notify);
        Assert.Equal(service.SharesCharacteristic ? paths.Notify : DeviceAt + "/service0010/char0014", paths.Write);
        Assert.Equal(BlueZObjects.WriteCommand, paths.WriteType);
    }

    [Fact]
    public void ACharacteristicWithoutWriteWithoutResponseIsWrittenWithResponse()
    {
        var paths = BlueZObjects.Gatt(Gatt(DeviceAt, BluetoothProfile.Services[1], "write"), DeviceAt);
        Assert.Equal(BlueZObjects.WriteRequest, paths.WriteType);
    }

    [Fact]
    public void TheServiceTableOrderDecidesWhenADeviceOffersSeveral()
    {
        var second = Gatt(DeviceAt, BluetoothProfile.Services[1], "write-without-response");
        var first = Service(DeviceAt, 0x30, "00001820-0000-1000-8000-00805f9b34fb");
        var firstCharacteristic = Characteristic(first.Path, 0x31, "00002a80-0000-1000-8000-00805f9b34fb", "notify", "write-without-response");
        var paths = BlueZObjects.Gatt([.. second, first, firstCharacteristic], DeviceAt);
        Assert.Equal(BluetoothProfile.Services[0], paths.Match);
        Assert.Equal(firstCharacteristic.Path, paths.Write);
    }

    [Fact]
    public void ADeviceWithoutTheServiceOrItsCharacteristicsIsRefused()
    {
        var other = Service(DeviceAt, 0x10, OtherUuid);
        AssertServiceNotFound([other, Characteristic(other.Path, 0x11, OtherUuid, "notify")]);
        var service = BluetoothProfile.Services[1];
        AssertServiceNotFound(Gatt(DeviceAt, service, "write").Take(2).ToList());
        var silent = Gatt(DeviceAt, BluetoothProfile.Services[0], "write")
            .Select(item => item.Interface(BlueZNames.GattCharacteristic) is null ? item : Characteristic(DeviceAt + "/service0010", 0x11, "00002a80-0000-1000-8000-00805f9b34fb", "write"))
            .ToList();
        AssertServiceNotFound(silent);
        AssertServiceNotFound(Gatt(DevicePath(Address + 1), service, "write"));
    }

    private static void AssertServiceNotFound(IReadOnlyList<BlueZObject> objects)
    {
        var error = Assert.Throws<AcaiaException>(() => BlueZObjects.Gatt(objects, DeviceAt));
        Assert.Equal(AcaiaErrorKind.ServiceNotFound, error.Kind);
    }
}

public sealed class BlueZErrorsTests
{
    [Theory]
    [InlineData("org.freedesktop.DBus.Error.AccessDenied", AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.Unauthorized)]
    [InlineData("org.bluez.Error.NotAuthorized", AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.Unauthorized)]
    [InlineData("org.freedesktop.DBus.Error.ServiceUnknown", AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.Unsupported)]
    [InlineData("org.freedesktop.DBus.Error.NameHasNoOwner", AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.Unsupported)]
    [InlineData("org.bluez.Error.NotReady", AcaiaErrorKind.BluetoothUnavailable, BluetoothIssue.PoweredOff)]
    [InlineData("org.freedesktop.DBus.Error.UnknownObject", AcaiaErrorKind.ScaleNotFound, null)]
    [InlineData("org.bluez.Error.DoesNotExist", AcaiaErrorKind.ScaleNotFound, null)]
    [InlineData("org.bluez.Error.Failed", AcaiaErrorKind.ConnectionFailed, null)]
    [InlineData("org.freedesktop.DBus.Error.NoReply", AcaiaErrorKind.ConnectionFailed, null)]
    public void ErrorRepliesAreTranslated(string name, AcaiaErrorKind kind, BluetoothIssue? issue)
    {
        var error = BlueZErrors.Translate(new DBusErrorReplyException(name, "message"));
        Assert.Equal(kind, error.Kind);
        Assert.Equal(issue, error.Issue);
    }

    [Fact]
    public void ABusThatCannotBeReachedMakesBluetoothUnavailable()
    {
        var missing = BlueZErrors.Translate(new DBusConnectFailedException("no socket", new SocketException((int)SocketError.AddressNotAvailable)));
        Assert.Equal(BluetoothIssue.Unsupported, missing.Issue);
        var denied = BlueZErrors.Translate(new DBusConnectFailedException("denied", new SocketException((int)SocketError.AccessDenied)));
        Assert.Equal(BluetoothIssue.Unauthorized, denied.Issue);
        var closed = BlueZErrors.Translate(new DBusConnectionClosedException("closed"));
        Assert.Equal(BluetoothIssue.Unsupported, closed.Issue);
        Assert.Equal(BluetoothIssue.Unauthorized, BlueZErrors.Translate(new UnauthorizedAccessException()).Issue);
    }

    [Fact]
    public void OtherErrorsFailTheConnectionAndAcaiaErrorsAreKept()
    {
        Assert.Equal(AcaiaErrorKind.ConnectionFailed, BlueZErrors.Translate(new InvalidOperationException()).Kind);
        var kept = new AcaiaException(AcaiaErrorKind.ServiceNotFound);
        Assert.Same(kept, BlueZErrors.Translate(kept));
    }
}
