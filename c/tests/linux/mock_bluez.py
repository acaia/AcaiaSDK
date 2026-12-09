#!/usr/bin/env python3
# Copyright 2026 Acaia Corp.
# SPDX-License-Identifier: Apache-2.0
"""A mock of BlueZ on a private D-Bus, for the tests of the Linux transport.

Run it with DBUS_SYSTEM_BUS_ADDRESS pointing at a private bus. It serves:

- One adapter, /org/bluez/hci0.
- Devices in range, heard every 50 ms while discovery runs: BlueZ then sets their RSSI, and it
  drops the RSSI of every device when discovery stops (the behaviour the transport assumes):
  - 80 named devices that are not scales, and 10 devices without a name;
  - PEARLS-1A2B (AA:BB:CC:DD:EE:01, -60 dBm): connects, resolves its services, notifies weights;
  - LUNAR-SLOW (AA:BB:CC:DD:EE:02, -70 dBm): Connect never answers;
  - PEARL-SLOWNOTIFY (AA:BB:CC:DD:EE:03, -50 dBm): connects, but StartNotify never answers;
  - AA:BB:CC:DD:EE:04 (-80 dBm) without a name, whose name CINCO-1234 arrives 300 ms after the
    first discovery starts;
  - 40 more scales, LUNAR-C00 to LUNAR-C39 (-95 dBm), more than a scan list holds.
- Devices BlueZ knows but does not hear: PYXIS-OLD (AA:BB:CC:DD:EE:06), out of range, and
  PEARL-BUSY (AA:BB:CC:DD:EE:07), connected.
- co.acaia.Mock at /co/acaia/mock: Counters (calls of GetAll on Device1, GetManagedObjects,
  StartDiscovery, StopDiscovery, and Connect and Disconnect per address), SetPowered, and
  SetInRange.
"""
import dbus
import dbus.mainloop.glib
import dbus.service
from gi.repository import GLib

dbus.mainloop.glib.DBusGMainLoop(set_as_default=True)
BUS = dbus.SystemBus()
NAME = dbus.service.BusName("org.bluez", BUS)

PROPS = "org.freedesktop.DBus.Properties"
OBJECT_MANAGER = "org.freedesktop.DBus.ObjectManager"
ADAPTER_IFACE = "org.bluez.Adapter1"
DEVICE_IFACE = "org.bluez.Device1"
SERVICE_IFACE = "org.bluez.GattService1"
CHAR_IFACE = "org.bluez.GattCharacteristic1"
ADAPTER = "/org/bluez/hci0"
SERVICE_UUID = "49535343-fe7d-4ae5-8fa9-9fafd205e455"
NOTIFY_UUID = "49535343-1e4d-4bd9-ba61-23c647249616"
WRITE_UUID = "49535343-8841-43f4-a8d4-ecbe34729bb3"

OBJECTS = {}
COUNTERS = {"GetAll": 0}
STATE = {"discovering": False, "notifying": False, "weight": 0, "named": False}
IN_RANGE = {}  # The devices that advertise, by path: their signal strength.
PENDING = []  # Replies that are never sent.


def count(key: str) -> None:
    COUNTERS[key] = COUNTERS.get(key, 0) + 1


def device_path(address: str) -> str:
    return ADAPTER + "/dev_" + address.replace(":", "_")


def frame(kind: int, payload: list) -> list:
    return [0xEF, 0xDD, kind] + payload + [sum(payload[0::2]) & 0xFF, sum(payload[1::2]) & 0xFF]


class Obj(dbus.service.Object):
    """An object with properties."""

    def __init__(self, path: str, interfaces: dict) -> None:
        super().__init__(BUS, path)
        self.path = path
        self.interfaces = interfaces
        OBJECTS[path] = self

    @dbus.service.method(PROPS, in_signature="s", out_signature="a{sv}")
    def GetAll(self, iface: str) -> dict:
        if iface == DEVICE_IFACE:
            count("GetAll")
        if iface not in self.interfaces:
            raise dbus.exceptions.DBusException(
                "no interface", name="org.freedesktop.DBus.Error.InvalidArgs")
        return self.interfaces[iface]

    @dbus.service.signal(PROPS, signature="sa{sv}as")
    def PropertiesChanged(self, iface: str, changed: dict, invalidated: list) -> None:
        pass

    def set(self, iface: str, key: str, value: object) -> None:
        self.interfaces[iface][key] = value
        self.PropertiesChanged(iface, {key: value}, [])


class Root(dbus.service.Object):
    """The object manager."""

    def __init__(self) -> None:
        super().__init__(BUS, "/")

    @dbus.service.method(OBJECT_MANAGER, out_signature="a{oa{sa{sv}}}")
    def GetManagedObjects(self) -> dict:
        count("GetManagedObjects")
        return {path: obj.interfaces for path, obj in OBJECTS.items()}

    @dbus.service.signal(OBJECT_MANAGER, signature="oa{sa{sv}}")
    def InterfacesAdded(self, path: str, interfaces: dict) -> None:
        pass


ROOT = Root()


class Mock(dbus.service.Object):
    """Counters and controls for the tests."""

    @dbus.service.method("co.acaia.Mock", out_signature="a{su}")
    def Counters(self) -> dict:
        return COUNTERS

    @dbus.service.method("co.acaia.Mock", in_signature="b")
    def SetPowered(self, powered: bool) -> None:
        OBJECTS[ADAPTER].set(ADAPTER_IFACE, "Powered", dbus.Boolean(powered))

    @dbus.service.method("co.acaia.Mock", in_signature="sb")
    def SetInRange(self, address: str, in_range: bool) -> None:
        path = device_path(address)
        if in_range:
            IN_RANGE[path] = -60
        else:
            IN_RANGE.pop(path, None)


class Adapter(Obj):
    @dbus.service.method(ADAPTER_IFACE, in_signature="a{sv}")
    def SetDiscoveryFilter(self, _filter: dict) -> None:
        pass

    @dbus.service.method(ADAPTER_IFACE)
    def StartDiscovery(self) -> None:
        count("StartDiscovery")
        if not self.interfaces[ADAPTER_IFACE]["Powered"]:
            raise dbus.exceptions.DBusException("off", name="org.bluez.Error.NotReady")
        if STATE["discovering"]:
            raise dbus.exceptions.DBusException("again", name="org.bluez.Error.InProgress")
        STATE["discovering"] = True
        GLib.timeout_add(50, hear)
        if not STATE["named"]:
            STATE["named"] = True
            GLib.timeout_add(300, name_arrives, OBJECTS[device_path("AA:BB:CC:DD:EE:04")])

    @dbus.service.method(ADAPTER_IFACE)
    def StopDiscovery(self) -> None:
        count("StopDiscovery")
        if not STATE["discovering"]:
            raise dbus.exceptions.DBusException("not", name="org.bluez.Error.Failed")
        STATE["discovering"] = False
        for obj in OBJECTS.values():
            if DEVICE_IFACE in obj.interfaces and "RSSI" in obj.interfaces[DEVICE_IFACE]:
                del obj.interfaces[DEVICE_IFACE]["RSSI"]
                obj.PropertiesChanged(DEVICE_IFACE, {}, ["RSSI"])


class Device(Obj):
    @dbus.service.method(DEVICE_IFACE, async_callbacks=("reply", "error"))
    def Connect(self, reply: object, error: object) -> None:
        address = self.interfaces[DEVICE_IFACE]["Address"]
        count("Connect " + address)
        if address.endswith(":02"):
            PENDING.append(reply)  # Never answers.
            return
        self.set(DEVICE_IFACE, "Connected", dbus.Boolean(True))
        GLib.timeout_add(100, add_gatt, self)
        reply()

    @dbus.service.method(DEVICE_IFACE)
    def Disconnect(self) -> None:
        count("Disconnect " + self.interfaces[DEVICE_IFACE]["Address"])
        STATE["notifying"] = False
        if self.interfaces[DEVICE_IFACE]["Connected"]:
            self.set(DEVICE_IFACE, "ServicesResolved", dbus.Boolean(False))
            self.set(DEVICE_IFACE, "Connected", dbus.Boolean(False))


class Characteristic(Obj):
    @dbus.service.method(CHAR_IFACE, async_callbacks=("reply", "error"))
    def StartNotify(self, reply: object, error: object) -> None:
        if "_03" in self.path:
            PENDING.append(reply)  # Never answers.
            return
        STATE["notifying"] = True
        GLib.timeout_add(100, notify, self)
        reply()

    @dbus.service.method(CHAR_IFACE)
    def StopNotify(self) -> None:
        STATE["notifying"] = False

    @dbus.service.method(CHAR_IFACE, in_signature="aya{sv}")
    def WriteValue(self, value: list, options: dict) -> None:
        count("WriteValue " + str(options.get("type", "")))


def device_props(address: str, name: "str | None", connected: bool = False) -> dict:
    props = {"Address": dbus.String(address), "Connected": dbus.Boolean(connected),
             "ServicesResolved": dbus.Boolean(False)}
    if name is not None:
        props["Name"] = dbus.String(name)
    return {DEVICE_IFACE: props}


def hear() -> bool:
    """Advertisements while discovery runs: BlueZ sets the RSSI of each device it hears."""
    if not STATE["discovering"]:
        return False
    for path, rssi in IN_RANGE.items():
        OBJECTS[path].interfaces[DEVICE_IFACE]["RSSI"] = dbus.Int16(rssi)
    return True


def add_device(address: str, name: "str | None", rssi: "int | None",
               connected: bool = False) -> "Device":
    path = device_path(address)
    device = Device(path, device_props(address, name, connected))
    if rssi is not None:
        IN_RANGE[path] = rssi
    return device


def name_arrives(device: "Device") -> bool:
    device.set(DEVICE_IFACE, "Name", dbus.String("CINCO-1234"))
    return False


def add_gatt(device: "Device") -> bool:
    base = device.path
    objects = [
        (base + "/service0008",
         {SERVICE_IFACE: {"UUID": dbus.String("0000180a-0000-1000-8000-00805f9b34fb")}}, Obj),
        (base + "/service0010", {SERVICE_IFACE: {"UUID": dbus.String(SERVICE_UUID)}}, Obj),
        (base + "/service0010/char0011",
         {CHAR_IFACE: {"UUID": dbus.String(NOTIFY_UUID), "Value": dbus.Array([], signature="y")}},
         Characteristic),
        (base + "/service0010/char0013", {CHAR_IFACE: {"UUID": dbus.String(WRITE_UUID)}},
         Characteristic),
    ]
    for path, interfaces, kind in objects:
        if path not in OBJECTS:
            kind(path, interfaces)
            ROOT.InterfacesAdded(path, interfaces)
    device.set(DEVICE_IFACE, "ServicesResolved", dbus.Boolean(True))
    return False


def notify(characteristic: "Characteristic") -> bool:
    if not STATE["notifying"]:
        return False
    STATE["weight"] += 3
    weight = STATE["weight"]
    data = frame(0x0C, [0x08, 0x05, weight & 0xFF, (weight >> 8) & 0xFF, 0, 0, 0x01, 0x00])
    characteristic.set(CHAR_IFACE, "Value", dbus.Array(data[:7], signature="y"))
    characteristic.set(CHAR_IFACE, "Value", dbus.Array(data[7:], signature="y"))
    return True


def main() -> None:
    Mock(BUS, "/co/acaia/mock")
    Adapter(ADAPTER, {ADAPTER_IFACE: {"Powered": dbus.Boolean(True),
                                      "Address": dbus.String("00:00:00:00:00:01")}})
    for index in range(80):
        add_device("11:22:33:44:55:%02X" % index, "Phone %d" % index, -60)
    for index in range(10):
        add_device("11:22:33:44:66:%02X" % index, None, -60)
    add_device("AA:BB:CC:DD:EE:01", "PEARLS-1A2B", -60)
    add_device("AA:BB:CC:DD:EE:02", "LUNAR-SLOW", -70)
    add_device("AA:BB:CC:DD:EE:03", "PEARL-SLOWNOTIFY", -50)
    add_device("AA:BB:CC:DD:EE:04", None, -80)
    for index in range(40):
        add_device("AA:BB:CC:DD:FF:%02X" % index, "LUNAR-C%02d" % index, -95)
    add_device("AA:BB:CC:DD:EE:06", "PYXIS-OLD", None)
    add_device("AA:BB:CC:DD:EE:07", "PEARL-BUSY", None, connected=True)
    GLib.MainLoop().run()


main()
