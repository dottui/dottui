#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
#
# One native.yml lane: restore and build, gather every DotTui.Verify evidence cell for the RID, then
# require the cells eng/native-cells.json marks as required for that RID to be passed. Advisory cells
# are reported as warnings. Runs the same way on a hosted runner and inside the Alpine container the
# linux-musl lanes use.
#
# Usage: bash eng/native-lane.sh <rid>
# Environment: DOTTUI_TEST_TERMINALS / DOTTUI_TEST_AUDIO name the emulator and audio-device manifests
# (read by Verify when set); without them those cells report unprovisioned.
#
# Must stay compatible with Bash 3.2: that is /bin/bash on the macOS runner images.
set -Eeuo pipefail

readonly rid="${1:?usage: eng/native-lane.sh <rid>}"
readonly cells_file="eng/native-cells.json"
readonly results="artifacts/test-results/${rid}/DotTui.IntegrationTests.NativePty"

if ! jq -e --arg rid "$rid" '.rids[$rid]' "$cells_file" > /dev/null; then
  printf '::error::%s has no entry for %s\n' "$cells_file" "$rid"
  exit 1
fi

# jq on the Windows runners writes CRLF line endings; a stray CR would corrupt every cell name and status.
jq_raw() { jq -r "$@" | tr -d '\r'; }

group() { printf '::group::%s\n' "$*"; }
endgroup() { printf '::endgroup::\n'; }

# Evidence steps never stop the lane: every cell must write its JSON so the gate below can judge it.
evidence() {
  group "$*"
  "$@" || printf 'evidence step exited %s: %s\n' "$?" "$*"
  endgroup
}

verify() {
  evidence dotnet run --project tools/DotTui.Verify -c Release --no-build -- "$@" --rid "$rid"
}

group "restore and build"
dotnet restore DotTui.slnx --configfile NuGet.config
dotnet build DotTui.slnx -c Release --no-restore
endgroup

verify test-prerequisites
verify native-fixtures
evidence dotnet test --project tests/DotTui.IntegrationTests/DotTui.IntegrationTests.csproj -c Release --no-build \
  --filter "TestCategory=native-pty" --results-directory "$results" --report-trx
verify native-pty --results "$results"
verify emulators
verify audio-devices
# DotTui.TestHost sets PublishAot itself; passing it globally would pull the AOT compiler into every
# referenced library's restore graph.
evidence dotnet publish tests/DotTui.TestHost/DotTui.TestHost.csproj -c Release -r "$rid" -o "artifacts/aot/${rid}"
verify aot --host "artifacts/aot/${rid}/DotTui.TestHost"

fail=0
status_of() {
  local file="artifacts/$1.json"
  if [[ -f "$file" ]]; then jq_raw '.status' "$file"; else printf 'missing'; fi
}
details_of() {
  local file="artifacts/$1.json"
  if [[ -f "$file" ]]; then jq_raw '.details' "$file"; else printf '%s was not written' "$file"; fi
}
# The jq programs are single-quoted on purpose: $rid in them is the jq variable bound by --arg.
# shellcheck disable=SC2016
while IFS= read -r cell; do
  status="$(status_of "$cell")"
  if [[ "$status" == "passed" ]]; then
    printf '%s/%s passed\n' "$rid" "$cell"
  else
    printf '::error::%s/%s is %s: %s\n' "$rid" "$cell" "$status" "$(details_of "$cell")"
    fail=1
  fi
done < <(jq_raw --arg rid "$rid" '.rids[$rid].required[]' "$cells_file")
# shellcheck disable=SC2016
while IFS= read -r cell; do
  printf '::warning::%s/%s (advisory) is %s: %s\n' "$rid" "$cell" "$(status_of "$cell")" "$(details_of "$cell")"
done < <(jq_raw --arg rid "$rid" '.rids[$rid].advisory[]' "$cells_file")
exit "$fail"
