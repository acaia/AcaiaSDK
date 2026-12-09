"""Sets up and drives a scale on the bluez5 template of python-dbusmock.

The integration tests run `python3 -m dbusmock --template bluez5 --system` on a private bus, then
run this script with one command. DBUS_SYSTEM_BUS_ADDRESS names the private bus.

Commands:
  init        Waits for the mock, then adds an adapter and a scale with the service of the protocol.
              Connect sets Connected, not ServicesResolved; WriteValue echoes the bytes as a
              notification and records the write type.
  resolve     Sets ServicesResolved, as BlueZ does once it has discovered the services.
  add         Adds a second scale.
  drop        Disconnects the scale from the remote side.
  malformed   Sends a PropertiesChanged signal without its dictionary from the notify characteristic.
  rmadapter   Removes the adapter and its devices.
  state       Prints Connected, Notifying, and the write types, one per line.
"""

import sys
import time

import dbus

DEVICE_IFACE = 'org.bluez.Device1'
CHAR_IFACE = 'org.bluez.GattCharacteristic1'
MOCK_IFACE = 'org.freedesktop.DBus.Mock'
SCALE = '/org/bluez/hci0/dev_AA_BB_CC_DD_EE_01'
SERVICE = SCALE + '/service0010'
NOTIFY = SERVICE + '/char0011'
WRITE = SERVICE + '/char0014'


def mock(bus, path):
    return dbus.Interface(bus.get_object('org.bluez', path), MOCK_IFACE)


def wait_for_bluez(bus):
    deadline = time.monotonic() + 15
    while not bus.name_has_owner('org.bluez'):
        if time.monotonic() > deadline:
            sys.exit('org.bluez did not appear on the bus')
        time.sleep(0.05)


def init(bus):
    wait_for_bluez(bus)
    bluez = dbus.Interface(bus.get_object('org.bluez', '/'), 'org.bluez.Mock')
    bluez.AddAdapter('hci0', 'host')
    device = bluez.AddDevice('hci0', 'AA:BB:CC:DD:EE:01', 'ACAIAM-O1234')
    mock(bus, device).AddMethod(DEVICE_IFACE, 'Connect', '', '',
                                "self.UpdateProperties('%s', {'Connected': dbus.Boolean(True)})" % DEVICE_IFACE)
    mock(bus, device).AddMethod(DEVICE_IFACE, 'Disconnect', '', '',
                                "self.UpdateProperties('%s', {'Connected': dbus.Boolean(False), "
                                "'ServicesResolved': dbus.Boolean(False)})" % DEVICE_IFACE)
    root = mock(bus, '/')
    root.AddObject(SERVICE, 'org.bluez.GattService1', {
        'UUID': '49535343-fe7d-4ae5-8fa9-9fafd205e455',
        'Primary': dbus.Boolean(True),
        'Device': dbus.ObjectPath(device),
    }, [])
    root.AddObject(NOTIFY, CHAR_IFACE, {
        'UUID': '49535343-1e4d-4bd9-ba61-23c647249616',
        'Service': dbus.ObjectPath(SERVICE),
        'Flags': dbus.Array(['notify'], signature='s'),
        'Notifying': dbus.Boolean(False),
        'Value': dbus.Array([], signature='y'),
    }, [('StartNotify', '', '', "self.UpdateProperties('%s', {'Notifying': dbus.Boolean(True)})" % CHAR_IFACE)])
    root.AddObject(WRITE, CHAR_IFACE, {
        'UUID': '49535343-8841-43f4-a8d4-ecbe34729bb3',
        'Service': dbus.ObjectPath(SERVICE),
        'Flags': dbus.Array(['write', 'write-without-response'], signature='s'),
        'MockTypes': dbus.Array([], signature='s'),
    }, [('WriteValue', 'aya{sv}', '',
         "self.props['%s']['MockTypes'].append(dbus.String(args[1].get('type', ''))); "
         "objects['%s'].UpdateProperties('%s', {'Value': dbus.Array(args[0], signature='y')})"
         % (CHAR_IFACE, NOTIFY, CHAR_IFACE))])


def state(bus):
    def get(path, iface, name):
        return bus.get_object('org.bluez', path).Get(iface, name, dbus_interface='org.freedesktop.DBus.Properties')
    print(bool(get(SCALE, DEVICE_IFACE, 'Connected')))
    print(bool(get(NOTIFY, CHAR_IFACE, 'Notifying')))
    print(','.join(get(WRITE, CHAR_IFACE, 'MockTypes')))


def main(command):
    bus = dbus.SystemBus()
    if command == 'init':
        init(bus)
    elif command == 'resolve':
        mock(bus, SCALE).UpdateProperties(DEVICE_IFACE, {'ServicesResolved': dbus.Boolean(True)})
    elif command == 'add':
        dbus.Interface(bus.get_object('org.bluez', '/'), 'org.bluez.Mock').AddDevice('hci0', 'AA:BB:CC:DD:EE:02', 'ACAIAM-O5678')
    elif command == 'drop':
        mock(bus, SCALE).UpdateProperties(DEVICE_IFACE, {'Connected': dbus.Boolean(False), 'ServicesResolved': dbus.Boolean(False)})
    elif command == 'malformed':
        mock(bus, NOTIFY).EmitSignal('org.freedesktop.DBus.Properties', 'PropertiesChanged', 's', [CHAR_IFACE])
    elif command == 'rmadapter':
        dbus.Interface(bus.get_object('org.bluez', '/'), 'org.bluez.Mock').RemoveAdapterWithDevices('hci0')
    elif command == 'state':
        state(bus)
    else:
        sys.exit('unknown command: ' + command)


if __name__ == '__main__':
    main(sys.argv[1])
