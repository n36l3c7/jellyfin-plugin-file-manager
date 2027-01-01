# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.1.0] - 2027-01-01

### Added

- "File Manager" page in the administrator Dashboard side menu.
- Configurable root folders, each with a name and an absolute server path, managed in the plugin settings.
- Folder browsing with breadcrumbs, sorting by name, size or modification date, folders first, and hidden files shown.
- File download through single-use tickets valid for two minutes, so the session token never appears in a URL.
- Read-only HTTP API under `/FileManager` for roots, folder listings and download tickets.
- Path guard: nothing outside the configured roots is reachable, and symbolic links are followed only when their target stays inside the same root.
- Administrator-only access.

[Unreleased]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.1.0
