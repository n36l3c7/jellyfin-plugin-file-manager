#!/usr/bin/env bash
# Prints the <Version> declared in Directory.Build.props.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$root/Directory.Build.props")"

if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "error: expected exactly one MAJOR.MINOR.PATCH <Version> in Directory.Build.props, found '$version'" >&2
  exit 1
fi

printf '%s\n' "$version"
