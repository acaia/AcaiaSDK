#!/bin/bash
# Copyright 2026 Acaia Corp.
# SPDX-License-Identifier: Apache-2.0
#
# Runs the tests of the Linux transport against the mock of BlueZ, on a private D-Bus that
# stands in for the system bus. Needs dbus-daemon, and Python 3 with the dbus and gi modules.
#
# Usage: run_mock_tests.sh <test program> <mock_bluez.py>
set -eu

test_program="$1"
mock="$2"

pid_file="$(mktemp)"
bus_address="$(dbus-daemon --session --fork --print-address=1 --print-pid=3 3> "$pid_file")"
bus_pid="$(cat "$pid_file")"
rm -f "$pid_file"
export DBUS_SYSTEM_BUS_ADDRESS="$bus_address"
export DBUS_SESSION_BUS_ADDRESS="$bus_address"

python3 "$mock" &
mock_pid=$!
trap 'kill "$mock_pid" "$bus_pid" 2> /dev/null || true' EXIT

# Wait until the mock owns the name of BlueZ.
for _ in $(seq 50); do
  if dbus-send --bus="$bus_address" --print-reply --dest=org.freedesktop.DBus / \
      org.freedesktop.DBus.NameHasOwner string:org.bluez 2> /dev/null | grep -q "boolean true"; then
    break
  fi
  sleep 0.1
done

"$test_program"
