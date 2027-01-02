#!/usr/bin/env python3
"""Checks the translations of the web pages against en.json, the reference.

Fails on unknown keys, mismatched placeholders, keys used by the pages or needed
for a server error but absent from en.json, and languages that are not listed,
registered and present alike. Missing translations only produce a warning.
"""

import json
import re
import sys
from pathlib import Path

PLUGIN = Path(__file__).resolve().parent.parent / "src" / "Jellyfin.Plugin.FileManager"
WEB = PLUGIN / "Web"
REFERENCE = "en.json"
# Prefixes of keys that are composed at run time.
DYNAMIC_PREFIXES = ("kind.", "error.")

PLACEHOLDER = re.compile(r"\{\w+\}")
SINGLE_KEY = re.compile(r"""\bt\(\s*(['"])(.+?)\1""")
PLURAL_KEY = re.compile(r"""\btn\(\s*(['"])(.+?)\1""")
MARKUP_KEY = re.compile(r"""\bdata-i18n(?:-[a-z-]+)?=(['"])(.*?)\1""")
TEMPLATE_PREFIX = re.compile(r"\bt\(\s*`([\w.]+\.)\$\{")
LANGUAGE_LIST = re.compile(r"\bLANGUAGES\s*=\s*\[([^\]]*)\]")
ERROR_ENUM = re.compile(r"\benum\s+FileManagerError\s*\{([^}]*)\}")


def load(path):
    with path.open(encoding="utf-8") as file:
        table = json.load(file)
    if not isinstance(table, dict) or not all(isinstance(value, str) for value in table.values()):
        raise ValueError(f"{path.name}: expected a flat object of strings")
    return table


def used_keys():
    """Yields (file name, key) for every literal key used by the pages."""
    for path in sorted(WEB.glob("*.js")):
        source = path.read_text(encoding="utf-8")
        for match in SINGLE_KEY.finditer(source):
            yield path.name, match.group(2)
        for match in PLURAL_KEY.finditer(source):
            # "other" is the form every language has.
            yield path.name, f"{match.group(2)}.other"
    for path in sorted(WEB.glob("*.html")):
        for match in MARKUP_KEY.finditer(path.read_text(encoding="utf-8")):
            yield path.name, match.group(2)


def check_keys(reference):
    """Yields a message for every key that en.json lacks."""
    used = list(used_keys())
    if not used:
        yield "no keys found in the pages: the check is not looking at them"
    for name, key in used:
        if key not in reference:
            yield f"{name}: key '{key}' is not in {REFERENCE}"

    prefixes = set(DYNAMIC_PREFIXES)
    for path in WEB.glob("*.js"):
        prefixes.update(TEMPLATE_PREFIX.findall(path.read_text(encoding="utf-8")))
    for prefix in sorted(prefixes):
        if not any(key.startswith(prefix) for key in reference):
            yield f"{REFERENCE}: no key starts with '{prefix}'"

    source = (PLUGIN / "Security" / "FileManagerError.cs").read_text(encoding="utf-8-sig")
    enum = ERROR_ENUM.search(re.sub(r"//.*", "", source))
    members = re.findall(r"^\s*([A-Za-z_]\w*)", enum.group(1), re.MULTILINE) if enum else []
    if not members:
        yield "FileManagerError.cs: no members found"
    for member in members:
        if f"error.{member}" not in reference:
            yield f"{REFERENCE}: missing key 'error.{member}' for a server error"


def check_languages():
    """Yields a message where the files, LANGUAGES and Plugin.cs disagree."""
    files = {path.stem for path in (WEB / "strings").glob("*.json")}
    match = LANGUAGE_LIST.search((WEB / "i18n.js").read_text(encoding="utf-8"))
    listed = set(re.findall(r"""['"]([\w-]+)['"]""", match.group(1))) if match else set()
    plugin = (PLUGIN / "Plugin.cs").read_text(encoding="utf-8-sig")

    if not listed:
        yield "i18n.js: the LANGUAGES list was not found"
    for tag in sorted(listed - files):
        yield f"i18n.js: '{tag}' is in LANGUAGES but strings/{tag}.json does not exist"
    for tag in sorted(files):
        if tag not in listed:
            yield f"strings/{tag}.json: '{tag}' is not in LANGUAGES (i18n.js)"
        if f'"filemanagerstrings-{tag}"' not in plugin or f'"strings.{tag}.json"' not in plugin:
            yield f"strings/{tag}.json: no page registration in Plugin.cs"


def main():
    reference = load(WEB / "strings" / REFERENCE)
    errors = [*check_keys(reference), *check_languages()]

    for path in sorted((WEB / "strings").glob("*.json")):
        if path.name == REFERENCE:
            continue
        table = load(path)
        for key, text in table.items():
            if key not in reference:
                errors.append(f"{path.name}: unknown key '{key}'")
            elif set(PLACEHOLDER.findall(text)) != set(PLACEHOLDER.findall(reference[key])):
                errors.append(f"{path.name}: placeholders of '{key}' differ from {REFERENCE}")
        for key in reference.keys() - table.keys():
            print(f"warning: {path.name}: missing key '{key}'")

    for error in errors:
        print(f"error: {error}", file=sys.stderr)
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
