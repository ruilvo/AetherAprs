#!/bin/bash
# This file is part of AetherAprs
# SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
# SPDX-License-Identifier: GPL-3.0-or-later

# Render the release body from the commits between two tags.
#
# GitHub's own generated notes are built from merged pull requests. This repository
# commits to main directly, so that generator has nothing to list and every release
# body collapses to a bare comparison link. The git history already carries the same
# information in its conventional-commit prefixes, so the body is derived from it.
#
# Usage: generate-release-notes.sh --tag v1.2.3 [options]
#   --tag TAG            The tag being released. Required.
#   --from TAG           The tag to compare against. Defaults to the nearest tag.
#   --output PATH        Write the notes here instead of stdout.
#   --apk-name NAME      Release asset name, when the package is already built.
#   --apk-sha256 DIGEST  Digest of that package.
#   --max-per-section N  Entries listed per section before the rest are summarised.
#   --repository OWNER/R  Override the repository inferred from 'origin'.

set -euo pipefail

TAG=""
FROM=""
OUTPUT=""
APK_NAME=""
APK_SHA256=""
REPOSITORY=""
MAX_PER_SECTION=10

usage() {
  sed -n '9,20p' "$0" | sed 's/^# \{0,1\}//'
}

while [ "$#" -gt 0 ]; do
  case "$1" in
    --tag) TAG="${2:?--tag requires a value}"; shift 2 ;;
    --from) FROM="${2:?--from requires a value}"; shift 2 ;;
    --output) OUTPUT="${2:?--output requires a value}"; shift 2 ;;
    --apk-name) APK_NAME="${2:?--apk-name requires a value}"; shift 2 ;;
    --apk-sha256) APK_SHA256="${2:?--apk-sha256 requires a value}"; shift 2 ;;
    --max-per-section) MAX_PER_SECTION="${2:?--max-per-section requires a value}"; shift 2 ;;
    --repository) REPOSITORY="${2:?--repository requires a value}"; shift 2 ;;
    --help|-h) usage; exit 0 ;;
    *) echo "error: unknown argument '$1'" >&2; exit 1 ;;
  esac
done

if [ -z "$TAG" ]; then
  echo "error: --tag is required" >&2
  exit 1
fi

if ! git rev-parse --verify --quiet "${TAG}^{commit}" >/dev/null; then
  echo "error: '$TAG' is not a tag or commit in this repository" >&2
  exit 1
fi

# An empty range would silently produce a release that documents nothing, so an
# explicit --from that is not an ancestor of the tag is refused instead.
if [ -n "$FROM" ]; then
  if ! git rev-parse --verify --quiet "${FROM}^{commit}" >/dev/null; then
    echo "error: the comparison tag '$FROM' is not a tag or commit in this repository" >&2
    exit 1
  fi
  if [ "$FROM" = "$TAG" ]; then
    echo "error: --from and --tag are both '$TAG'; there is nothing to compare" >&2
    exit 1
  fi
else
  FROM=$(git describe --tags --abbrev=0 --match 'v*' "${TAG}^{commit}^" 2>/dev/null || true)
fi

if [ -n "$REPOSITORY" ]; then
  :
else
  REMOTE=$(git remote get-url origin 2>/dev/null || true)
  case "$REMOTE" in
    *github.com[:/]*)
      REPOSITORY=$(printf '%s' "$REMOTE" | sed -E 's#.*github\.com[:/]##; s#\.git$##')
      ;;
  esac
fi

if [ -n "$FROM" ]; then
  RANGE="${FROM}..${TAG}"
else
  RANGE="$TAG"
fi

# Conventional prefixes, mapped to the section that renders them. A commit whose
# subject carries no recognisable prefix is still news to a user, so it is listed
# under "Other" rather than dropped.
SECTION_ORDER=(feat fix perf refactor docs delete build test other)

declare -A SECTION_TITLES=(
  [feat]="Features"
  [fix]="Fixes"
  [perf]="Performance"
  [refactor]="Refactoring"
  [docs]="Documentation"
  [delete]="Removals"
  [build]="Build and tooling"
  [test]="Tests"
  [other]="Other changes"
)

declare -A SECTION_LINES=()
declare -A SECTION_COUNT=()
TOTAL=0

while IFS=$'\t' read -r commit subject; do
  if [ -z "${commit:-}" ]; then
    continue
  fi
  TOTAL=$((TOTAL + 1))

  scope=""
  summary="$subject"
  key="other"

  if [[ $subject =~ ^([A-Za-z]+)(\(([^\)]*)\))?!?:[[:space:]]*(.+)$ ]]; then
    type=$(printf '%s' "${BASH_REMATCH[1]}" | tr '[:upper:]' '[:lower:]')
    scope="${BASH_REMATCH[3]}"
    summary="${BASH_REMATCH[4]}"
    case "$type" in
      feat|feature) key="feat" ;;
      fix|bugfix) key="fix" ;;
      perf) key="perf" ;;
      refactor|style) key="refactor" ;;
      docs|doc) key="docs" ;;
      delete|remove|revert) key="delete" ;;
      build|ci|chore|deps) key="build" ;;
      test|tests) key="test" ;;
      *) key="other" ;;
    esac
  fi

  if [ -n "$scope" ]; then
    line="- **${scope}**: ${summary}"
  else
    line="- ${summary}"
  fi

  if [ -n "$REPOSITORY" ]; then
    line="${line} ([\`${commit}\`](https://github.com/${REPOSITORY}/commit/${commit}))"
  else
    line="${line} (\`${commit}\`)"
  fi

  SECTION_COUNT["$key"]=$(( ${SECTION_COUNT[$key]:-0} + 1 ))
  if [ "${SECTION_COUNT[$key]}" -le "$MAX_PER_SECTION" ]; then
    SECTION_LINES["$key"]+="${line}"$'\n'
  fi
  # tformat, not format: `format` leaves the final commit unterminated, so `while read`
  # discards it at EOF and the oldest commit of every release would go unmentioned.
done < <(git log --no-merges --pretty=tformat:'%h%x09%s' "$RANGE")

emit() {
  if [ -n "$OUTPUT" ]; then
    printf '%s' "$1" >> "$OUTPUT"
  else
    printf '%s' "$1"
  fi
}

if [ -n "$OUTPUT" ]; then
  : > "$OUTPUT"
fi

emit "## AetherAprs ${TAG#v}"$'\n\n'

case "$TAG" in
  *-alfa.*|*-alpha.*)
    emit "> **Alpha build.** Behaviour and stored data may still change between alpha releases. Install it alongside a backup you can fall back to."$'\n\n'
    ;;
  *-beta.*)
    emit "> **Beta build.** Feature-complete for this minor version; what remains is defect fixing."$'\n\n'
    ;;
  *-rc.*)
    emit "> **Release candidate.** Shipped only after the release checks pass; a newer candidate supersedes it."$'\n\n'
    ;;
esac

if [ "$TOTAL" -eq 0 ]; then
  emit "_No commits are recorded between the previous release and this tag._"$'\n\n'
else
  for key in "${SECTION_ORDER[@]}"; do
    if [ -z "${SECTION_LINES[$key]:-}" ]; then
      continue
    fi
    emit "### ${SECTION_TITLES[$key]}"$'\n\n'
    emit "${SECTION_LINES[$key]}"
    hidden=$(( ${SECTION_COUNT[$key]} - MAX_PER_SECTION ))
    if [ "$hidden" -gt 0 ]; then
      if [ -n "$FROM" ] && [ -n "$REPOSITORY" ]; then
        emit "_…and ${hidden} more in the [full changelog](https://github.com/${REPOSITORY}/compare/${FROM}...${TAG})._"$'\n'
      else
        emit "_…and ${hidden} more._"$'\n'
      fi
    fi
    emit $'\n'
  done
fi

emit "### Artifacts"$'\n\n'

if [ -n "$APK_NAME" ]; then
  emit "- \`${APK_NAME}\` — the signed APK for this release."$'\n'
  if [ -n "$APK_SHA256" ]; then
    emit "- \`${APK_NAME}.sha256\` — verify the download with \`sha256sum -c\`:"$'\n\n'
    emit '  ```'$'\n'
    emit "  ${APK_SHA256}  ${APK_NAME}"$'\n'
    emit '  ```'$'\n'
  fi
else
  emit "- \`AetherAprs-v${TAG#v}.apk\` — the signed APK, with a matching \`.sha256\`."$'\n'
fi

emit "- A CycloneDX **SBOM** of the exact dependency graph this APK was built from, with its checksum."$'\n'
emit "- A **build-provenance attestation**, checkable with \`gh attestation verify <apk>\`."$'\n'
emit $'\n'
emit "Android 13 (API 33) or newer. The Android version code is packed from the tag, so every release installs over the previous one."$'\n'

if [ -n "$FROM" ] && [ -n "$REPOSITORY" ]; then
  emit $'\n'"**Full changelog**: https://github.com/${REPOSITORY}/compare/${FROM}...${TAG}"$'\n'
fi