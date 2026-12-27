#!/bin/sh
set -eu

repo="zendep-dev/Zen-Harness"
version="${1:-}"
if [ -z "$version" ]; then
  version="$(curl -fsSL "https://api.github.com/repos/$repo/releases/latest" | sed -n 's/.*"tag_name": "\([^"]*\)".*/\1/p')"
fi
[ -n "$version" ] || { echo "No release found. Pass a version tag." >&2; exit 1; }

os="$(uname -s)"
arch="$(uname -m)"
case "$os/$arch" in
  Darwin/arm64|Darwin/aarch64) rid=macos-arm64 ;;
  Darwin/x86_64) rid=macos-x64 ;;
  Linux/x86_64|Linux/amd64) rid=linux-x64 ;;
  Linux/aarch64|Linux/arm64) rid=linux-arm64 ;;
  *) echo "Unsupported platform: $os/$arch" >&2; exit 1 ;;
esac

asset="zen-harness-$version-$rid.tar.gz"
url="https://github.com/$repo/releases/download/$version/$asset"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT HUP INT TERM
curl -fsSL "$url" -o "$tmp/$asset"
curl -fsSL "$url.sha256" -o "$tmp/$asset.sha256"
expected="$(awk '{print $1}' "$tmp/$asset.sha256")"
actual="$(shasum -a 256 "$tmp/$asset" | awk '{print $1}')"
[ "$expected" = "$actual" ] || { echo "Checksum mismatch." >&2; exit 1; }

install_dir="${ZEN_HARNESS_INSTALL_DIR:-$HOME/.local/bin}"
mkdir -p "$install_dir"
tar -xzf "$tmp/$asset" -C "$tmp"
install -m 755 "$tmp/Zen-Harness" "$install_dir/zen-harness"
ln -sf zen-harness "$install_dir/zen"
echo "Installed zen and zen-harness to $install_dir"
case ":$PATH:" in *":$install_dir:"*) ;; *) echo "Add to PATH: export PATH=\"$install_dir:\$PATH\"" ;; esac
