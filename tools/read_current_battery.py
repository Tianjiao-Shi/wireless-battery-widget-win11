"""Read the current battery values of the HXG KB1 keyboard and K-snake X9 mouse.

This is a one-shot diagnostic used by the desktop widget. It performs no writes
to the devices and exits after one read attempt per device.

Dependencies (run without changing the project environment):
    uv run --with bleak --with hidapi python tools/read_current_battery.py
"""

from __future__ import annotations

import asyncio
import argparse
import json
import sys
from typing import Any


KEYBOARD_NAME = "HXG KB1"
KEYBOARD_ADDRESS = "C3:8E:0B:6B:A1:C9"
MOUSE_VENDOR_ID = 0xA8A5
MOUSE_PRODUCT_ID = 0x2255
MOUSE_USAGE_PAGE = 0xFF01
MOUSE_USAGE = 0x10


async def read_keyboard() -> dict[str, Any]:
    # The Windows Runtime path works for devices that are already paired and
    # connected but are not discoverable during a fresh BLE scan.
    from winrt.windows.devices.bluetooth import BluetoothCacheMode, BluetoothLEDevice
    from winrt.windows.devices.bluetooth.genericattributeprofile import (
        GattCharacteristicUuids,
        GattServiceUuids,
    )

    result: dict[str, Any] = {"device": KEYBOARD_NAME, "transport": "Bluetooth LE"}
    address = int(KEYBOARD_ADDRESS.replace(":", ""), 16)
    device = await BluetoothLEDevice.from_bluetooth_address_async(address)
    if device is None:
        raise RuntimeError("Windows could not open HXG KB1")
    try:
        services = await device.get_gatt_services_for_uuid_async(GattServiceUuids.battery)
        if services.status.name != "SUCCESS" or not services.services:
            raise RuntimeError(f"Battery Service unavailable: {services.status}")
        characteristics = await services.services[0].get_characteristics_for_uuid_async(
            GattCharacteristicUuids.battery_level
        )
        if characteristics.status.name != "SUCCESS" or not characteristics.characteristics:
            raise RuntimeError(f"Battery Level unavailable: {characteristics.status}")
        value = await characteristics.characteristics[0].read_value_async()
        if value.status.name != "SUCCESS":
            raise RuntimeError(f"Battery read failed: {value.status}")
        from winrt.windows.storage.streams import DataReader

        reader = DataReader.from_buffer(value.value)
        raw = bytearray(reader.unconsumed_buffer_length)
        reader.read_bytes(raw)
        if not raw:
            raise RuntimeError("Battery Level returned an empty value")
        result.update({"battery_percent": raw[0], "raw": list(raw)})
        return result
    finally:
        device.close()


def read_mouse() -> dict[str, Any]:
    import hid

    devices = hid.enumerate(MOUSE_VENDOR_ID, MOUSE_PRODUCT_ID)
    candidates = [
        item
        for item in devices
        if item.get("usage_page") == MOUSE_USAGE_PAGE
        and item.get("usage") == MOUSE_USAGE
    ]
    if not candidates:
        raise RuntimeError(
            f"X9 receiver HID interface not found; enumerated {len(devices)} matching USB device(s)"
        )

    path = candidates[0]["path"]
    # This is the same 65-byte command used by the X9 web configurator.
    command = [0] * 65
    command[1:11] = [0x55, 0x30, 0xA5, 0x0B, 0x2E, 0x01, 0x01, 0x01, 0x00, 0x00]

    device = hid.device()
    device.open_path(path)
    try:
        # WebHID uses sendReport(), then receives the answer as an inputreport.
        device.write(command)
        response = bytes(device.read(64, timeout_ms=1500))
    finally:
        device.close()

    if len(response) < 10 or response[0:2] != bytes((0xAA, 0x30)):
        raise RuntimeError(f"Unexpected X9 HID response: {list(response)}")
    return {
        "device": "K-snake X9",
        "transport": "2.4G proprietary HID",
        "battery_percent": response[8],
        "charging": bool(response[9]),
        "raw": list(response),
    }


async def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--mouse-only", action="store_true")
    parser.add_argument("--keyboard-only", action="store_true")
    args = parser.parse_args()
    output: dict[str, Any] = {}
    if not args.mouse_only:
        try:
            output["keyboard"] = await read_keyboard()
        except Exception as exc:  # Keep the other device readable if one fails.
            output["keyboard_error"] = f"{type(exc).__name__}: {exc}"
    if not args.keyboard_only:
        try:
            output["mouse"] = read_mouse()
        except Exception as exc:
            output["mouse_error"] = f"{type(exc).__name__}: {exc}"

    print(json.dumps(output, ensure_ascii=False, indent=2))
    return 0 if "keyboard" in output or "mouse" in output else 1


if __name__ == "__main__":
    raise SystemExit(asyncio.run(main()))
