"""Read the current battery values of the EVO75s keyboard and K-snake X9 mouse.

This is a one-shot diagnostic used by the desktop widget. It performs no writes
to device configuration and exits after one read attempt per device.

Dependencies (run without changing the project environment):
    uv run --python 3.12 --with hidapi python tools/read_current_battery.py
"""

from __future__ import annotations

import argparse
import json
from typing import Any


KEYBOARD_NAME = "EVO75s"
KEYBOARD_VENDOR_ID = 0x19F5
KEYBOARD_PRODUCT_ID = 0x8F17
KEYBOARD_USAGE_PAGE = 0xFF31
KEYBOARD_USAGE = 0x0074

MOUSE_NAME = "K-snake X9"
MOUSE_VENDOR_ID = 0xA8A5
MOUSE_PRODUCT_ID = 0x2255
MOUSE_USAGE_PAGE = 0xFF01
MOUSE_USAGE = 0x0010


def _find_hid_path(vendor_id: int, product_id: int, usage_page: int, usage: int, label: str) -> bytes:
    import hid

    devices = hid.enumerate(vendor_id, product_id)
    candidates = [
        item
        for item in devices
        if item.get("usage_page") == usage_page and item.get("usage") == usage
    ]
    if not candidates:
        raise RuntimeError(
            f"{label} receiver HID interface not found; enumerated {len(devices)} matching USB device(s)"
        )
    return candidates[0]["path"]


def read_keyboard() -> dict[str, Any]:
    import hid

    path = _find_hid_path(
        KEYBOARD_VENDOR_ID,
        KEYBOARD_PRODUCT_ID,
        KEYBOARD_USAGE_PAGE,
        KEYBOARD_USAGE,
        KEYBOARD_NAME,
    )

    # 65-byte report (leading 0x00 report ID + 64-byte Ticktype/NuPhyIO GetFunc battery query).
    command = [0] * 65
    command[1:9] = [0x55, 0x05, 0x00, 0x21, 0x01, 0x20, 0x00, 0x00]

    device = hid.device()
    device.open_path(path)
    try:
        device.write(command)
        response = bytes(device.read(64, timeout_ms=1500))
    finally:
        device.close()

    if len(response) < 9 or response[0:2] != bytes((0xAA, 0x05)) or response[4:6] != bytes((0x01, 0x20)):
        raise RuntimeError(f"Unexpected {KEYBOARD_NAME} HID response: {list(response[:16])}")

    raw_battery = response[8]
    percent = raw_battery & 0x7F
    if percent > 100:
        raise RuntimeError(f"Invalid {KEYBOARD_NAME} battery value: {percent}")

    return {
        "device": KEYBOARD_NAME,
        "transport": "2.4G proprietary HID",
        "battery_percent": percent,
        "charging": bool(raw_battery & 0x80),
        "raw": list(response),
    }


def read_mouse() -> dict[str, Any]:
    import hid

    path = _find_hid_path(
        MOUSE_VENDOR_ID,
        MOUSE_PRODUCT_ID,
        MOUSE_USAGE_PAGE,
        MOUSE_USAGE,
        MOUSE_NAME,
    )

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
        raise RuntimeError(f"Unexpected X9 HID response: {list(response[:16])}")
    return {
        "device": MOUSE_NAME,
        "transport": "2.4G proprietary HID",
        "battery_percent": response[8],
        "charging": bool(response[9]),
        "raw": list(response),
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--mouse-only", action="store_true")
    parser.add_argument("--keyboard-only", action="store_true")
    args = parser.parse_args()
    output: dict[str, Any] = {}
    if not args.mouse_only:
        try:
            output["keyboard"] = read_keyboard()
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
    raise SystemExit(main())
