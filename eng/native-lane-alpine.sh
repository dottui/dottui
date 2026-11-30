#!/bin/sh
# SPDX-License-Identifier: MIT
#
# Entry point for the linux-musl native.yml lanes, run as root inside an Alpine container with the
# repository mounted as the working directory: installs the musl toolchain the lane needs (the newest
# .NET 10 SDK, a C compiler for the PTY fixture, the NativeAOT prerequisites, and the xterm and
# ALSA tools the emulator and audio-device manifests are checked against), then runs eng/native-lane.sh.
#
# Usage: sh eng/native-lane-alpine.sh <rid>
set -eu

rid="${1:?usage: eng/native-lane-alpine.sh <rid>}"

apk add --no-cache bash jq curl ca-certificates icu-libs krb5-libs libgcc libintl libssl3 libstdc++ zlib \
  build-base clang lld zlib-dev xterm alsa-utils

curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
# The newest SDK of the channel, as the other lanes get: global.json names the lowest allowed (10.0.100,
# rolling forward), whose NativeAOT compiler package has a known vulnerability that the restore refuses.
bash /tmp/dotnet-install.sh --channel 10.0 --install-dir /usr/share/dotnet
export DOTNET_ROOT=/usr/share/dotnet
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

exec bash eng/native-lane.sh "$rid"
