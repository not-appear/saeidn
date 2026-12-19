#!/usr/bin/env bash
# SaeidN: bundles the experimental Concord core (concord-net/concord, a Rust
# Clash/mihomo-YAML core) beside mihomo for custom configs:
#
#   bin/concord/concord.exe, the pinned v0.1.0+3 Windows build, verified
#     against the SHA-256 the release publishes;
#   bin/concord/LICENSE, Concord's GPL-3.0-or-later license text at the tag;
#   bin/concord/NOTICE.txt, naming the program, version and source.
#
# Usage: package-concord.sh <os>-<arch> <bin folder>
# Only windows-64 and windows-arm64 are bundled; anything else is a no-op.
# A failed checksum or license fetch fails the packaging.
set -o errexit
set -o pipefail
set -o nounset

CONCORD_TAG="v0.1.0+3"
CONCORD_TAG_URL="v0.1.0%2B3"

case "${1:-}" in
  windows-64)
    asset="concord-v0.1.0.3-x86_64-pc-windows-msvc.exe"
    sha256="6ddccdbb94b4fb5de537ea2f649142a4fca306826711729fd099ef42cbb94d42"
    ;;
  windows-arm64)
    asset="concord-v0.1.0.3-aarch64-pc-windows-msvc.exe"
    sha256="f3657035e4c0342a0e29c26c74149dca94a3f0b8df9bd9f17848c91003ec1043"
    ;;
  *)
    echo "package-concord: no Concord bundle for ${1:-unknown}, skipping"
    exit 0
    ;;
esac

bin_dir="${2:?usage: package-concord.sh <os>-<arch> <bin folder>}"
dest="$bin_dir/concord"
mkdir -p "$dest"

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

curl -fsSL -o "$tmp/concord.exe" \
  "https://github.com/concord-net/concord/releases/download/$CONCORD_TAG_URL/$asset"
echo "$sha256  $tmp/concord.exe" | sha256sum -c -
cp -f "$tmp/concord.exe" "$dest/concord.exe"

curl -fsSL -o "$dest/LICENSE" \
  "https://raw.githubusercontent.com/concord-net/concord/$CONCORD_TAG_URL/LICENSE"

cat > "$dest/NOTICE.txt" <<EOF
Concord $CONCORD_TAG (experimental core bundled with SaeidN)
Source: https://github.com/concord-net/concord
License: GPL-3.0-or-later (see LICENSE beside this file)
The binary is the unmodified upstream Windows build $asset,
SHA-256 $sha256.
EOF

echo "package-concord: bundled $asset into $dest"
