#!/bin/bash
# This file is part of AetherAprs
# SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
# SPDX-License-Identifier: GPL-3.0-or-later
#
# Copies the interesting device diagnostics into a directory so the workflow can
# upload them.
#
# Usage: collect-device-log.sh <output-directory>
#
# Every adb call is bounded. This script runs from a trap while the emulator is being
# torn down, so an adb that waits for a device that is already gone would hang the job
# instead of reporting why it failed - which is exactly the failure this script exists
# to explain.

set -uo pipefail

OUTPUT_DIR=${1:-artifacts}
mkdir -p "$OUTPUT_DIR"

# A device that is not listed is not worth waiting for.
if ! timeout 20 adb devices 2>/dev/null | grep -q "emulator"; then
  echo "No emulator attached; nothing to collect." >&2
  exit 0
fi

PACKAGE=${PACKAGE:-com.AetherRadio.AetherAprs}

timeout 30 adb logcat -d > "$OUTPUT_DIR/logcat.txt" 2>/dev/null || true
timeout 30 adb shell dumpsys activity activities > "$OUTPUT_DIR/activities.txt" 2>/dev/null || true
timeout 30 adb shell dumpsys gfxinfo "$PACKAGE" > "$OUTPUT_DIR/gfxinfo.txt" 2>/dev/null || true
timeout 30 adb shell "ls -la /sdcard/Android/media/$PACKAGE" > "$OUTPUT_DIR/app-data.txt" 2>/dev/null || true

# The startup sequence logs one line per step; keeping only those makes a failed boot
# readable instead of a wall of framework noise.
if [ -f "$OUTPUT_DIR/logcat.txt" ]; then
  grep -E "AetherAprs|FATAL EXCEPTION|ANR in" "$OUTPUT_DIR/logcat.txt" \
    > "$OUTPUT_DIR/startup.txt" 2>/dev/null || true
fi

echo "Collected device diagnostics into $OUTPUT_DIR" >&2
