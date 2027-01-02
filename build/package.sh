#!/usr/bin/env bash
# Builds the plugin and packs its assembly into <output-dir>/file-manager_<version>.zip.
# Prints the path of the zip on standard output; build logs go to standard error.
set -euo pipefail

if [[ $# -ne 2 ]]; then
  echo "usage: package.sh <version> <output-dir>" >&2
  exit 2
fi

version="$1"
output_dir="$2"

if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "error: version must be MAJOR.MINOR.PATCH, got '$version'" >&2
  exit 2
fi

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
assembly="Jellyfin.Plugin.FileManager.dll"

build_dir="$(mktemp -d)"
trap 'rm -rf "$build_dir"' EXIT

dotnet build "$root/src/Jellyfin.Plugin.FileManager" -c Release -o "$build_dir" >&2

mkdir -p "$output_dir"
zip_path="$output_dir/file-manager_$version.zip"
rm -f "$zip_path"

if command -v zip >/dev/null 2>&1; then
  zip -q -j -X "$zip_path" "$build_dir/$assembly"
else
  python="python3"
  "$python" -c '' >/dev/null 2>&1 || python="python"
  "$python" -c '
import sys, zipfile

with zipfile.ZipFile(sys.argv[1], "w", zipfile.ZIP_DEFLATED) as archive:
    archive.write(sys.argv[2], sys.argv[3])
' "$zip_path" "$build_dir/$assembly" "$assembly"
fi

printf '%s\n' "$zip_path"
