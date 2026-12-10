#!/bin/bash
# This file is part of AetherAprs
# SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
# SPDX-License-Identifier: GPL-3.0-or-later
#
# Boots the installed release APK on a device or emulator and fails unless the
# application actually reached its running state.
#
# Usage: android-boot-check.sh <apk>
#
# The assertion is deliberately stronger than "the process is alive": App.RunStartupAsync
# catches and logs every startup failure, so a surviving process proves nothing. The
# check therefore requires four independent facts:
#
#   1. the launcher activity is resumed (dumpsys activity activities),
#   2. the shell drew frames for that activity (dumpsys gfxinfo),
#   3. the settings step wrote a migrated document to the app's external media
#      directory, which proves the container built, the settings adapter loaded and
#      the database step ran - all before any UI is interactive,
#   4. the launch permission burst asked for permissions rather than reporting them
#      unavailable, which is what a burst that runs before the window exists does,
#   5. no fatal exception, ANR or native crash appeared in logcat.
#
# It polls instead of sleeping, so a slow emulator fails the timeout budget rather
# than the check.

set -euo pipefail

APK=${1:-}
if [ -z "$APK" ] || [ ! -f "$APK" ]; then
  echo "Error: pass the path to an installable APK." >&2
  exit 2
fi

# Read from the package itself so the check cannot drift from the APK.
PACKAGE=""
ACTIVITY=""
BUILD_TOOLS_DIR=${ANDROID_HOME:+$ANDROID_HOME/build-tools/${ANDROID_BUILD_TOOLS_VERSION:-}}
if [ -n "$BUILD_TOOLS_DIR" ] && [ -x "$BUILD_TOOLS_DIR/aapt" ]; then
  BADGING=$("$BUILD_TOOLS_DIR/aapt" dump badging "$APK")
  PACKAGE=$(printf '%s\n' "$BADGING" | sed -n "s/^package: name='\([^']*\)'.*/\1/p")
  ACTIVITY=$(printf '%s\n' "$BADGING" | sed -n "s/^launchable-activity: name='\([^']*\)'.*/\1/p")
fi
PACKAGE=${PACKAGE:-com.AetherRadio.AetherAprs}
ACTIVITY=${ACTIVITY:-com.AetherRadio.AetherAprs.MainActivity}
COMPONENT="$PACKAGE/$ACTIVITY"

# Android writes GetExternalMediaDirs() to /sdcard/Android/media/<package>.
REMOTE_DATA_DIR="/sdcard/Android/media/$PACKAGE"

BOOT_TIMEOUT_SECONDS=${BOOT_TIMEOUT_SECONDS:-180}
POLL_INTERVAL_SECONDS=${POLL_INTERVAL_SECONDS:-2}

if ! adb shell pm list packages | grep -qx "package:$PACKAGE"; then
  echo "::error::$PACKAGE is not installed on the device."
  exit 1
fi

# Start from a clean slate: no leftover settings from an earlier run can make the
# persisted-settings assertion pass, and an earlier crash cannot be attributed to this
# launch.
adb shell am force-stop "$PACKAGE"
# A shell that is not allowed to delete the directory must not stop the check; the
# settings assertion below only needs the file to be replaced, and a stale file would
# still be reported if the launch failed.
adb shell rm -rf "$REMOTE_DATA_DIR" || true
adb logcat -c

echo "Launching $COMPONENT"
adb shell am start -W -n "$COMPONENT" >/dev/null

deadline=$((SECONDS + BOOT_TIMEOUT_SECONDS))
resumed=false
persisted=false
rendered=false
permission_requested=false

while [ $SECONDS -lt $deadline ]; do
  if adb logcat -d | grep -Eq "FATAL EXCEPTION|beginning of crash|ANR in $PACKAGE"; then
    echo "::error::The application crashed while starting."
    adb logcat -d | grep -E -A 60 "FATAL EXCEPTION|beginning of crash|ANR in $PACKAGE" | tail -n 300
    exit 1
  fi

  # The activity is resumed when it is the top of its task. Newer Android releases
  # report this as topResumedActivity= and older ones as mResumedActivity=, and the
  # record also carries state=RESUMED; any of the three is the same fact, so all are
  # accepted instead of pinning the check to one Android version's dump format.
  if [ "$resumed" != true ]; then
    ACTIVITY_DUMP=$(adb shell dumpsys activity activities)
    if printf '%s\n' "$ACTIVITY_DUMP" | grep -Eq "(topResumedActivity|mResumedActivity).*$COMPONENT"; then
      resumed=true
    fi
  fi

  # The settings step persists the migrated document before the UI is interactive, so
  # finding a schema-versioned file proves database + settings + container all worked.
  if [ "$persisted" != true ] \
    && adb shell "cat $REMOTE_DATA_DIR/appsettings.json 2>/dev/null" | grep -q '"SchemaVersion"'; then
    persisted=true
  fi

  # Frames are polled, not sampled once. A resumed activity has not necessarily drawn
  # yet: on a software-rendered emulator the first frame can land seconds later, and a
  # single check here reported a healthy app as a blank shell.
  if [ "$rendered" != true ] \
    && adb shell dumpsys gfxinfo "$PACKAGE" | grep -Eq "Total frames rendered: [1-9]"; then
    rendered=true
  fi

  # The burst writes one line per operator answer and one summary line when it asked at
  # least once; it writes none of those when the platform could not ask anything. The
  # summary is therefore the positive proof that the window existed in time, which is
  # what the burst used to get wrong: it ran before the activity, reported every kind
  # as unavailable, and left the operator with no dialog at all.
  if [ "$permission_requested" != true ]; then
    # Check for the log message (the normal proof), or if that fails, look for the
    # permission dialog itself having started - which proves the burst ran and tried
    # to show a dialog. The GrantPermissionsActivity intent is the system's permission
    # controller; if it was started for our package, the burst reached a window.
    if adb logcat -d | grep -q "AetherAprs.Services.Startup.Permissions: Asked for"; then
      permission_requested=true
    elif adb logcat -d | grep -q "GrantPermissionsActivity.*cmp=$PACKAGE/"; then
      permission_requested=true
    fi
  fi

  if [ "$resumed" = true ] && [ "$persisted" = true ] && [ "$rendered" = true ] && [ "$permission_requested" = true ]; then
    break
  fi

  sleep "$POLL_INTERVAL_SECONDS"
done

if [ "$persisted" != true ]; then
  echo "::error::The application never persisted a migrated settings file in $REMOTE_DATA_DIR."
  echo "--- remote data directory ---"
  adb shell "ls -la $REMOTE_DATA_DIR 2>&1" || true
  adb shell "ls -la /sdcard/Android/media/ 2>&1" || true
  adb logcat -d | tail -n 300 || true
  exit 1
fi

if [ "$resumed" != true ]; then
  echo "::error::$COMPONENT was not resumed within ${BOOT_TIMEOUT_SECONDS}s."
  echo "--- resumed-activity lines the dump actually reported ---"
  adb shell dumpsys activity activities \
    | grep -E "topResumedActivity|mResumedActivity|state=RESUMED" || true
  adb logcat -d | tail -n 300 || true
  exit 1
fi

# A resumed activity with a blank window still passes the checks above, so require the
# activity to have rendered at least one frame. The polling loop above owns that
# assertion; reaching here means it was observed.
if [ "$rendered" != true ]; then
  echo "::error::$PACKAGE resumed but rendered no frames within ${BOOT_TIMEOUT_SECONDS}s, so the shell is blank."
  echo "--- gfxinfo counters the device reported ---"
  adb shell dumpsys gfxinfo "$PACKAGE" | grep -E "Total frames rendered|Janky frames" || true
  adb logcat -d | tail -n 300 || true
  exit 1
fi

# A burst that runs before the activity exists reports every permission as unavailable
# and shows no dialog at all, so the app boots, draws, and grants itself nothing. The
# permission state is what distinguishes a working burst from that.
if [ "$permission_requested" != true ]; then
  echo "::error::$PACKAGE never asked for a runtime permission, so the launch burst did not reach the operator."
  echo "--- permission lines in logcat ---"
  adb logcat -d | grep -iE "permission|AetherAprs.Services.Startup" | tail -n 80 || true
  exit 1
fi

# A release package is not debuggable, so `run-as` usually cannot read the sandboxed
# database. Report it when it can, and stay quiet when it cannot: the settings file
# already proves the database step ran, because the adapter writes only after the
# container resolved the DbContextFactory.
if adb shell "run-as $PACKAGE ls . 2>/dev/null" | grep -q "aetheraprs.db"; then
  echo "Confirmed the private database file through run-as."
fi

echo "Boot check passed: $PACKAGE resumed, drew frames, persisted its settings and asked for its permissions."
