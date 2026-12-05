#!/bin/bash
# This file is part of AetherAprs
# SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
# SPDX-License-Identifier: GPL-3.0-or-later
#
# Installs the APK, runs the boot check, and always leaves diagnostics behind.
#
# Usage: run-emulator-boot.sh <apk>
#
# This exists as a file because the emulator action executes every line of its
# `script` input as a separate `sh -c`: variables, `set` options and EXIT traps do
# not survive from one line to the next. A multi-line script there silently loses
# its trap (so nothing is collected) and expands its own variables to nothing.

set -uo pipefail

APK=${1:-}
if [ -z "$APK" ] || [ ! -f "$APK" ]; then
  echo "Error: pass the path to an installable APK." >&2
  exit 2
fi

# GITHUB_WORKSPACE is not exported into the action's shell, so the path is resolved
# from this script's own location: the file lives in <repo>/.github/scripts.
REPO_ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
ARTIFACTS="$REPO_ROOT/artifacts"
mkdir -p "$ARTIFACTS"

# The device log is collected while the emulator is still alive, because the action
# kills it as soon as this script returns.
collect() {
  bash "$REPO_ROOT/.github/scripts/collect-device-log.sh" "$ARTIFACTS" || true
}
trap collect EXIT

adb install -r "$APK" 2>&1 | tee "$ARTIFACTS/install.log"
install_status=${PIPESTATUS[0]}
if [ "$install_status" -ne 0 ]; then
  echo "::error::The APK could not be installed."
  exit 1
fi

# The check's own reasoning is the most useful artifact when it fails: it says which
# assertion gave up and what the device reported.
bash "$REPO_ROOT/.github/scripts/android-boot-check.sh" "$APK" 2>&1 \
  | tee "$ARTIFACTS/boot-check.log"
