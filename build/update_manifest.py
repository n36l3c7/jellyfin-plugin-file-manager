#!/usr/bin/env python3
"""Adds a released version to the Jellyfin plugin repository manifest."""

import argparse
import hashlib
import json
import re
import sys
from datetime import datetime

VERSION_FIELDS = ("version", "changelog", "targetAbi", "sourceUrl", "checksum", "timestamp")


class ManifestError(Exception):
    """A validation error that stops the update."""


def load_plugin(path, expected_guid=None):
    """Loads a manifest and returns its single plugin object."""
    with open(path, encoding="utf-8") as stream:
        try:
            manifest = json.load(stream)
        except json.JSONDecodeError as error:
            raise ManifestError(f"{path}: invalid JSON: {error}") from error

    if not isinstance(manifest, list) or len(manifest) != 1 or not isinstance(manifest[0], dict):
        raise ManifestError(f"{path}: expected an array with exactly one plugin object")

    plugin = manifest[0]
    guid = plugin.get("guid")
    if not isinstance(guid, str) or not guid:
        raise ManifestError(f"{path}: the plugin object has no guid")
    if expected_guid is not None and guid != expected_guid:
        raise ManifestError(f"{path}: guid '{guid}' does not match the template guid '{expected_guid}'")

    versions = plugin.get("versions")
    if not isinstance(versions, list):
        raise ManifestError(f"{path}: 'versions' must be an array")
    for entry in versions:
        if not isinstance(entry, dict) or not all(isinstance(entry.get(field), str) for field in VERSION_FIELDS):
            raise ManifestError(f"{path}: every version entry needs the string fields {', '.join(VERSION_FIELDS)}")

    return plugin


def changelog_section(path, version):
    """Returns the body of the '## [version]' section of the changelog."""
    with open(path, encoding="utf-8") as stream:
        lines = stream.read().splitlines()

    heading = f"## [{version}]"
    start = next((index for index, line in enumerate(lines) if line.startswith(heading)), None)
    if start is None:
        raise ManifestError(f"{path}: no '{heading}' section")

    body = []
    for line in lines[start + 1:]:
        if line.startswith("## ["):
            break
        body.append(line)

    text = "\n".join(body).strip()
    if not text:
        raise ManifestError(f"{path}: the '{heading}' section is empty")
    return text


def md5_of(path):
    """Returns the lowercase hexadecimal MD5 of a file, as Jellyfin expects it."""
    digest = hashlib.md5(usedforsecurity=False)
    with open(path, "rb") as stream:
        for chunk in iter(lambda: stream.read(65536), b""):
            digest.update(chunk)
    return digest.hexdigest()


def write_text(path, text):
    with open(path, "w", encoding="utf-8", newline="\n") as stream:
        stream.write(text)


def update(arguments):
    if not re.fullmatch(r"\d+\.\d+\.\d+", arguments.version):
        raise ManifestError(f"version must be MAJOR.MINOR.PATCH, got '{arguments.version}'")
    if not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", arguments.target_abi):
        raise ManifestError(f"target ABI must have four numeric parts, got '{arguments.target_abi}'")
    try:
        datetime.strptime(arguments.timestamp, "%Y-%m-%dT%H:%M:%SZ")
    except ValueError as error:
        raise ManifestError(f"timestamp must look like 2000-01-31T00:00:00Z, got '{arguments.timestamp}'") from error

    template = load_plugin(arguments.template)
    versions = []
    if arguments.previous is not None:
        versions = load_plugin(arguments.previous, template["guid"])["versions"]

    version = f"{arguments.version}.0"
    if any(entry["version"] == version for entry in versions):
        raise ManifestError(f"version {version} is already in the manifest")

    changelog = changelog_section(arguments.changelog, arguments.version)
    entry = {
        "version": version,
        "changelog": changelog,
        "targetAbi": arguments.target_abi,
        "sourceUrl": arguments.source_url,
        "checksum": md5_of(arguments.zip),
        "timestamp": arguments.timestamp,
    }

    plugin = dict(template, versions=[entry, *versions])
    write_text(arguments.output, json.dumps([plugin], indent=2, ensure_ascii=False) + "\n")
    if arguments.notes_output is not None:
        write_text(arguments.notes_output, changelog + "\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--template", required=True, help="manifest template with the plugin metadata")
    parser.add_argument("--previous", help="manifest of the previous release; omit for the first release")
    parser.add_argument("--version", required=True, help="released version, MAJOR.MINOR.PATCH")
    parser.add_argument("--target-abi", required=True, help="minimum Jellyfin ABI, four numeric parts")
    parser.add_argument("--zip", required=True, help="plugin package, used for the checksum")
    parser.add_argument("--source-url", required=True, help="download URL of the plugin package")
    parser.add_argument("--changelog", required=True, help="path to CHANGELOG.md")
    parser.add_argument("--timestamp", required=True, help="release time, ISO 8601 UTC")
    parser.add_argument("--output", required=True, help="manifest to write")
    parser.add_argument("--notes-output", help="also write the changelog section to this file")

    try:
        update(parser.parse_args())
    except (ManifestError, OSError, UnicodeError) as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
